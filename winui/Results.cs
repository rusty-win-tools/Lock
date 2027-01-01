using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private void UpdateViews()
    {
        UpdateStatus();
        for (int i = 0; i < views.Length; i++) Filter(i, true);
    }

    private void Filter(int index, bool keepSelection = false)
    {
        if (rebuilding) return;
        var view = views[index];
        string query = view.Search.Text.Trim();
        bool Hit(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        bool Match(Owner owner) => Hit(owner.Name) || Hit(owner.Image) || Hit(owner.Kind) || Hit(owner.Pid.ToString()) || owner.Services.Any(Hit);
        if (index == Selection)
            view.Matches = Enumerable.Range(0, roots.Count).Where(i => Hit(roots[i])).ToArray();
        else if (report is not { } data)
            view.Matches = [];
        else if (index == Processes)
            view.Matches = Enumerable.Range(0, data.Processes.Length).Where(i =>
            {
                var app = data.Processes[i];
                return Match(app) || app.Files.Any(f => Hit(data.Files[f].Path));
            }).ToArray();
        else
            view.Matches = Enumerable.Range(0, data.Files.Length).Where(i =>
            {
                var file = data.Files[i];
                return (onlyBusy.IsChecked != true || file.Users.Length != 0) &&
                    (Hit(file.Path) || file.Users.Any(p => Match(data.Processes[p])));
            }).ToArray();
        int position = keepSelection ? Array.IndexOf(view.Matches, view.Selected) : -1;
        view.Page = position < 0 ? 0 : position / PageSize;
        Fill(index);
    }

    private void Page(int index, int delta)
    {
        var view = views[index];
        view.Page = Math.Clamp(view.Page + delta, 0, Math.Max(0, (view.Matches.Length - 1) / PageSize));
        Fill(index);
    }

    private void Fill(int index)
    {
        var view = views[index];
        int first = view.Page * PageSize;
        int last = Math.Min(view.Matches.Length, first + PageSize);
        int selected = -1;
        rebuilding = true;
        try
        {
            view.List.Items.Clear();
            for (int i = first; i < last; i++)
            {
                int number = view.Matches[i];
                if (number == view.Selected) selected = i - first;
                view.List.Items.Add(ResultRow(index, number));
            }
            view.List.SelectedIndex = last > first ? Math.Max(selected, 0) : -1;
            view.Selected = view.List.SelectedItem is ListViewItem { Tag: int target } ? target : -1;
            if (view.Selected >= 0) view.List.ScrollIntoView(view.List.SelectedItem);
            bool filtered = view.Search.Text.Trim().Length > 0 || index == Files && onlyBusy.IsChecked == true;
            view.Reset.IsEnabled = view.Search.Text.Length > 0 || filtered;
            view.Results.Visibility = ShowIf(last > first);
            view.Empty.Visibility = ShowIf(last == first);
            view.Empty.Content = last == first ? NoResults(index, filtered) : null;
            bool paged = view.Matches.Length > PageSize;
            view.Pager.Visibility = ShowIf(paged);
            view.Previous.IsEnabled = first > 0;
            view.Next.IsEnabled = last < view.Matches.Length;
            view.Count.Text = paged ? $"{first + 1:N0}–{last:N0} of {view.Matches.Length:N0}"
                : filtered ? $"{last:N0} matched" : $"{last:N0} shown";
        }
        finally { rebuilding = false; }
        ShowDetail(index);
    }

    private Border NoResults(int index, bool filtered)
    {
        if (roots.Count == 0)
            return RustyUi.Empty("\uE8E5", "Drop files or folders here",
                "Choose local files with Ctrl+O or add entire folders with Ctrl+Shift+O.");
        if (index != Selection && report == null)
            return RustyUi.Empty("\uE9D9", "Waiting for results",
                "Windows reports which processes are using the selected files after each inspection.");
        if (filtered)
            return RustyUi.Empty("\uE721", "No matches",
                index == Files && onlyBusy.IsChecked == true
                    ? "Turn off In use only or clear the filters to see all checked files."
                    : "Try a different search or clear it to restore the list.");
        if (report is { Stopped: true } or { IssueCount: > 0 })
            return RustyUi.Empty("\uE7BA", "Inspection incomplete", "Review the selection before checking these files again.");
        return report is { Files.Length: > 0 }
            ? RustyUi.Empty("\uE9D9", "No processes reported", "Windows didn’t report any processes using these files at the last check.")
            : RustyUi.Empty("\uE8A5", "No files checked", "The selection contained no regular files. Add a file or try another folder.");
    }

    private static Grid ResultHeader(int index)
    {
        string label = index switch { Processes => "Process and type", Files => "File and path", _ => "Selected path" };
        string tail = index switch { Processes => "Files", Files => "Processes", _ => "Type" };
        return ResultLine(index, RustyUi.Cell(label, muted: true), tail, "PID", true);
    }

    private static Grid ResultLine(int index, FrameworkElement name, string tail, string pid, bool header = false)
    {
        var value = RustyUi.Cell(tail, numeric: index != Selection, muted: header || index == Selection);
        var line = index == Processes
            ? RustyUi.Cells((name, 1), (RustyUi.Cell(pid, numeric: true, muted: header), 1), (value, 1))
            : RustyUi.Cells((name, 1), (value, 1));
        if (index == Processes) line.ColumnDefinitions[1].Width = new GridLength(84);
        line.ColumnDefinitions[^1].Width = new GridLength(index switch { Processes => 50, Files => 82, _ => 60 });
        double inset = header ? 4 : 6;
        line.Padding = new Thickness(12, inset, 14, inset);
        return line;
    }

    private ListViewItem ResultRow(int index, int number)
    {
        var menu = new MenuFlyout();
        void Command(string text, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += async (_, _) => await GuardAsync(action);
            menu.Items.Add(item);
        }
        string title, subtitle, glyph, tail, description;
        string pid = "";
        if (index == Processes)
        {
            var owner = report!.Processes[number];
            title = owner.Name;
            subtitle = owner.Kind;
            pid = owner.Pid.ToString();
            tail = owner.Files.Length.ToString("N0");
            description = $"{title} · {subtitle} · PID {pid} · Files: {tail}";
            glyph = "\uE8A7";
            Command("Copy PID", () => Copy(pid));
            if (owner.Image is { } path) Command("Copy executable path", () => Copy(path));
        }
        else
        {
            string path = index == Selection ? roots[number] : report!.Files[number].Path;
            int count = index == Files ? report!.Files[number].Users.Length : 0;
            title = Path.GetFileName(path);
            if (title.Length == 0) title = path;
            subtitle = path;
            bool folder = index == Selection && folderInputs.Contains(path);
            tail = index == Files ? count.ToString("N0") : folder ? "Folder" : "File";
            description = index == Files ? $"{path} · Processes: {tail}" : $"{tail} · {path}";
            glyph = folder ? "\uE8B7" : count > 0 ? "\uE72E" : "\uE8A5";
            Command("Copy path", () => Copy(path));
            Command("Show in Explorer", () => Reveal(path, index == Selection));
            if (index == Selection) Command("Remove from selection", () => Remove(false));
        }
        var name = RustyUi.Cell(title);
        name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var content = new StackPanel { Spacing = 2, Children = { name } };
        if (title != subtitle) content.Children.Add(RustyUi.Cell(subtitle, muted: true));
        var identity = RustyUi.Cells((new FontIcon { Glyph = glyph, FontSize = 16 }, 1), (content, 1));
        identity.ColumnDefinitions[0].Width = GridLength.Auto;
        var row = new ListViewItem
        {
            Tag = number, ContextFlyout = menu, Style = StyleFor("ResultItem"), Padding = new Thickness(0),
            Content = ResultLine(index, identity, tail, pid)
        };
        menu.Opening += (_, _) => views[index].List.SelectedItem = row;
        AutomationProperties.SetName(row, description);
        ToolTipService.SetToolTip(row, description);
        return row;
    }

    private static TextBlock DetailTitle(string text)
    {
        var title = Heading(text);
        title.TextWrapping = TextWrapping.Wrap;
        title.TextTrimming = TextTrimming.None;
        title.IsTextSelectionEnabled = true;
        return title;
    }

    private static Grid Fact(string label, string value, bool numeric = false)
    {
        var reading = RustyUi.Cell(value, numeric);
        reading.TextWrapping = TextWrapping.Wrap;
        reading.TextTrimming = TextTrimming.None;
        reading.IsTextSelectionEnabled = true;
        var line = RustyUi.Cells((RustyUi.Cell(label, muted: true), 1), (reading, 2));
        line.ColumnDefinitions[0].Width = new GridLength(80);
        return line;
    }

    private Panel PathActions(string path, bool input = false) => RustyUi.Toolbar(
        ActionButton("Copy path", () => Copy(path)), ActionButton("Show in Explorer", () => Reveal(path, input)));

    private void ReviewSelection()
    {
        GoTo(Selection);
        if (report is { IssueCount: > 0 } or { Stopped: true })
            DispatcherQueue.TryEnqueue(() =>
            {
                if (hostIndex == Selection) issues.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            });
    }

    private void ShowSelection(StackPanel details, int selected)
    {
        removeInput.IsEnabled = selected >= 0;
        if (selected >= 0)
        {
            string path = roots[selected];
            details.Children.Add(RustyUi.Badge(folderInputs.Contains(path) ? "Folder · includes subfolders" : "Individual file"));
            details.Children.Add(Paragraph(path));
            details.Children.Add(PathActions(path, true));
        }
        issues.Children.Clear();
        if (report is { } snapshot)
        {
            issues.Children.Add(Heading($"Scan issues · {snapshot.IssueCount:N0}"));
            if (snapshot.Stopped) issues.Children.Add(Paragraph("Inspection stopped. Recheck to run a full inspection."));
            for (int n = 0; n < snapshot.Issues.Length; n++)
            {
                var number = RustyUi.Cell($"{n + 1}", numeric: true, muted: true);
                number.VerticalAlignment = VerticalAlignment.Top;
                var row = RustyUi.Cells((number, 1), (Paragraph(snapshot.Issues[n]), 1));
                row.ColumnDefinitions[0].Width = new GridLength(22);
                issues.Children.Add(row);
            }
            if (snapshot.Issues.Length < snapshot.IssueCount)
                issues.Children.Add(Paragraph($"Showing the first {snapshot.Issues.Length:N0} issues."));
            details.Children.Add(issues);
        }
        details.Children.Add(Heading("Inspection scope"));
        if (roots.Count > 0)
        {
            details.Children.Add(Fact("Folders", folderInputs.Count.ToString("N0"), true));
            details.Children.Add(Fact("Single files", (roots.Count - folderInputs.Count).ToString("N0"), true));
        }
        details.Children.Add(Paragraph("Folders include regular files in subfolders. Lock skips links and junctions and checks up to 10,000 files or 25,000 entries."));
        details.Children.Add(RustyUi.Inset(Paragraph("Removing an input or clearing the selection never deletes files.")));
    }

    private void ShowDetail(int index)
    {
        var view = views[index];
        var panel = view.Details.Children;
        panel.Clear();
        view.Reader.ChangeView(null, 0, null, true);
        int i = view.Selected;
        if (index == Selection)
        {
            ShowSelection(view.Details, i);
        }
        else if (report is not { } data)
        {
            panel.Add(Heading(index == Processes ? "Who is using this file?" : "Which files are in use?"));
            panel.Add(Paragraph(index == Processes
                ? "Select a process to see its executable, services and affected files. Choose an affected file to see all its processes."
                : "Choose a checked file to see the processes Windows reported. Use In use only to hide files with no reported processes."));
            if (roots.Count > 0) panel.Add(Paragraph("Recheck (F5) inspects the current selection."));
            panel.Add(RustyUi.Inset(Paragraph("Lock keeps results in memory. It never closes handles, stops processes or changes permissions.")));
        }
        else if (i < 0)
        {
            if (view.Matches.Length > 0)
            {
                panel.Add(Heading(index == Processes ? "Select a process" : "Select a file"));
                panel.Add(Paragraph("Use the arrow keys to move through the results."));
                return;
            }
            panel.Add(Heading("Last inspection"));
            panel.Add(Fact("Checked", checkedAt ?? "—", true));
            panel.Add(Fact("Files", data.Files.Length.ToString("N0"), true));
            panel.Add(Fact("Processes", data.Processes.Length.ToString("N0"), true));
            if (data.IssueCount > 0 || data.Stopped)
                panel.Add(Paragraph("These results are incomplete. Check for skipped files in Selection."));
            else panel.Add(Paragraph("Use Recheck (F5) to ask Windows again. Files may still be unavailable for other reasons."));
            var actions = RustyUi.Toolbar(ActionButton("Review selection", () => { ReviewSelection(); return Task.CompletedTask; }));
            if (index == Processes && data.Files.Length > 0)
                actions.Children.Add(ActionButton("Show checked files", () =>
                {
                    views[Files].Search.Text = "";
                    onlyBusy.IsChecked = false;
                    GoTo(Files);
                    return Task.CompletedTask;
                }));
            panel.Add(actions);
        }
        else if (index == Processes)
        {
            var owner = data.Processes[i];
            panel.Add(DetailTitle(owner.Name));
            string started = owner.Started > 0 ? DateTimeOffset.FromFileTime(owner.Started).ToString("g") : "Unknown";
            panel.Add(Fact("Type", owner.Kind));
            panel.Add(Fact("PID", owner.Pid.ToString(), true));
            panel.Add(Fact("Started", started, true));
            if (owner.Services.Length > 0) panel.Add(Fact("Services", string.Join(", ", owner.Services)));
            panel.Add(Caption("Executable"));
            panel.Add(Paragraph(owner.Image ?? "Executable unavailable. The process may have exited or be protected."));
            var copy = RustyUi.Toolbar(ActionButton("Copy PID", () => Copy(owner.Pid.ToString())));
            if (owner.Image is { } image) copy.Children.Add(ActionButton("Copy executable path", () => Copy(image)));
            panel.Add(copy);
            panel.Add(RustyUi.Inset(Paragraph(owner.Advice)));
            panel.Add(Heading($"Affected files · {owner.Files.Length:N0}"));
            panel.Add(Related(Files, owner.Files, n => data.Files[n].Path));
        }
        else
        {
            var file = data.Files[i];
            panel.Add(DetailTitle(Path.GetFileName(file.Path)));
            panel.Add(Paragraph(file.Path));
            panel.Add(PathActions(file.Path));
            panel.Add(Heading($"Reported processes · {file.Users.Length:N0}"));
            if (file.Users.Length == 0) panel.Add(RustyUi.Inset(Paragraph("Windows reported no process using this file at the time of inspection.")));
            else panel.Add(Related(Processes, file.Users, n => $"{data.Processes[n].Name} · PID {data.Processes[n].Pid} · {data.Processes[n].Kind}"));
        }
    }

    private StackPanel Related(int index, int[] items, Func<int, string> label)
    {
        var links = new StackPanel { Spacing = 5 };
        const int size = 12;
        void Show(int start)
        {
            links.Children.Clear();
            int end = Math.Min(start + size, items.Length);
            if (items.Length > size)
            {
                var pages = RustyUi.Toolbar(RustyUi.Badge($"{start + 1:N0}–{end:N0} of {items.Length:N0}"));
                if (start > 0) pages.Children.Add(ActionButton("Back", () => { Show(start - size); return Task.CompletedTask; }));
                if (end < items.Length) pages.Children.Add(ActionButton("More", () => { Show(end); return Task.CompletedTask; }));
                links.Children.Add(pages);
            }
            for (int p = start; p < end; p++)
            {
                int selected = items[p];
                string text = label(selected);
                var button = ActionButton(text, () =>
                {
                    var target = views[index];
                    rebuilding = true;
                    try { target.Search.Text = ""; }
                    finally { rebuilding = false; }
                    target.Selected = selected;
                    Filter(index, true);
                    GoTo(index);
                    return Task.CompletedTask;
                });
                var link = RustyUi.Cells((new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, 1),
                    (new FontIcon { Glyph = "\uE76C", FontSize = 13 }, 1));
                link.ColumnDefinitions[1].Width = GridLength.Auto;
                button.Content = link;
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                AutomationProperties.SetName(button, $"Show {(index == Files ? "file" : "process")} details: {text}");
                string copied = index == Files ? text : report!.Processes[selected].Pid.ToString();
                var copy = new MenuFlyoutItem { Text = index == Files ? "Copy file path" : "Copy PID" };
                copy.Click += async (_, _) => await GuardAsync(() => Copy(copied));
                var menu = new MenuFlyout();
                menu.Items.Add(copy);
                button.ContextFlyout = menu;
                links.Children.Add(button);
            }
        }
        Show(0);
        return links;
    }

    private Task Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Notify("Copied to the clipboard.", InfoBarSeverity.Success);
        return Task.CompletedTask;
    }

    private async Task Reveal(string path, bool input = false)
    {
        var state = await CallAsync(new { op = input ? "checkLocation" : "checkFile", path });
        if (state.GetProperty("folder").GetBoolean())
        {
            if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path)))
                throw new IOException("File Explorer could not open this folder.");
            return;
        }
        var file = await StorageFile.GetFileFromPathAsync(path);
        var folder = await file.GetParentAsync() ?? throw new IOException("The parent folder is unavailable.");
        var options = new FolderLauncherOptions();
        options.ItemsToSelect.Add(file);
        if (!await Launcher.LaunchFolderAsync(folder, options)) throw new IOException("File Explorer could not open this folder.");
    }
}
