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
            bool paged = view.Matches.Length > PageSize;
            view.Pager.Visibility = ShowIf(paged);
            view.Previous.IsEnabled = first > 0;
            view.Next.IsEnabled = last < view.Matches.Length;
            view.Count.Text = paged ? $"{first + 1:N0}–{last:N0} / {view.Matches.Length:N0}" : $"{last:N0} shown";
        }
        finally { rebuilding = false; }
        ShowDetail(index);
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
        string title, subtitle, glyph;
        if (index == Processes)
        {
            var owner = report!.Processes[number];
            title = owner.Name;
            subtitle = $"PID {owner.Pid} · {owner.Kind} · {owner.Files.Length:N0} files";
            glyph = "\uE8A7";
            Command("Copy PID", () => Copy(owner.Pid.ToString()));
            if (owner.Image is { } path) Command("Copy executable path", () => Copy(path));
        }
        else
        {
            string path = index == Selection ? roots[number] : report!.Files[number].Path;
            int count = index == Files ? report!.Files[number].Users.Length : 0;
            title = Path.GetFileName(path);
            if (title.Length == 0) title = path;
            subtitle = index == Selection ? path : $"{(count == 0 ? "No users reported" : $"{count} users")} · {path}";
            glyph = index == Selection && folderInputs.Contains(path) ? "\uE8B7" : count > 0 ? "\uE72E" : "\uE8A5";
            Command("Copy path", () => Copy(path));
            Command("Show in Explorer", () => Reveal(path, index == Selection));
            if (index == Selection) Command("Remove from selection", () => Remove(false));
        }
        var content = new StackPanel { Spacing = 2, Children = { Label(title), Caption(subtitle) } };
        var row = new ListViewItem
        {
            Tag = number, ContextFlyout = menu, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Row(new FontIcon { Glyph = glyph }, content, new Grid()), Padding = new Thickness(6, 8, 6, 8)
        };
        menu.Opening += (_, _) => views[index].List.SelectedItem = row;
        AutomationProperties.SetName(row, $"{title} · {subtitle}");
        ToolTipService.SetToolTip(row, subtitle);
        return row;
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
            panel.Add(Heading($"Selection · {roots.Count:N0}"));
            if (i >= 0)
            {
                string path = roots[i];
                panel.Add(Caption(folderInputs.Contains(path) ? "Folder · includes subfolders" : "Individual file"));
                panel.Add(Paragraph(path));
                panel.Add(ActionButton("Copy path", () => Copy(path)));
                panel.Add(ActionButton("Show in Explorer", () => Reveal(path, true)));
            }
            panel.Add(Paragraph("Removing an input never deletes files. Folders expand to regular files, up to 10,000 files or 25,000 entries. Links and junctions are skipped."));
            if (report is { } snapshot)
            {
                if (snapshot.Stopped) panel.Add(Paragraph("Inspection stopped. These results are incomplete."));
                panel.Add(Heading($"Issues · {snapshot.IssueCount:N0}"));
                foreach (string issue in snapshot.Issues) panel.Add(Paragraph(issue));
                if (snapshot.Issues.Length < snapshot.IssueCount) panel.Add(Caption("Showing the first 32 issues."));
            }
        }
        else if (report is not { } data)
        {
            panel.Add(Heading("Who is using this file?"));
            panel.Add(Paragraph(roots.Count == 0 ? "Drop a file or folder here, or choose Add files or Add folder." :
                "Recheck the current selection to see reported file use."));
            panel.Add(Paragraph("Lock never closes a handle, stops a process or changes permissions. Selected paths and results stay in this session."));
        }
        else if (i < 0)
        {
            bool filtered = view.Search.Text.Length > 0 || index == Files && onlyBusy.IsChecked == true;
            panel.Add(Heading(filtered ? "No matching results" : data.Files.Length == 0 ? "No files checked" : "No processes reported"));
            if (filtered) panel.Add(Paragraph("Change the search or filter to see other results."));
            if (data.IssueCount > 0 || data.Stopped)
            {
                panel.Add(Paragraph("These results are incomplete. Check the inputs and issues before trying again."));
                panel.Add(ActionButton("Review selection", () => { GoTo(Selection); return Task.CompletedTask; }));
            }
            else if (!filtered) panel.Add(Paragraph("Use Recheck to query Windows again. Files may still be unavailable for other reasons."));
            if (!filtered && !data.Stopped && data.IssueCount == 0)
                panel.Add(ActionButton("Review selection", () => { GoTo(Selection); return Task.CompletedTask; }));
            if (index == Processes && data.Files.Length > 0)
                panel.Add(ActionButton("Show checked files", () =>
                {
                    views[Files].Search.Text = "";
                    onlyBusy.IsChecked = false;
                    GoTo(Files);
                    return Task.CompletedTask;
                }));
        }
        else if (index == Processes)
        {
            var owner = data.Processes[i];
            panel.Add(Heading(owner.Name));
            string started = owner.Started > 0 ? DateTimeOffset.FromFileTime(owner.Started).ToString("g") : "Unknown";
            panel.Add(Paragraph($"{owner.Kind} · PID {owner.Pid}\nStarted {started}"));
            panel.Add(Paragraph(owner.Image ?? "Executable unavailable. The process may have exited or be protected."));
            var copy = Line(ActionButton("Copy PID", () => Copy(owner.Pid.ToString())));
            if (owner.Image is { } image) copy.Children.Add(ActionButton("Copy path", () => Copy(image)));
            panel.Add(copy);
            if (owner.Services.Length > 0) panel.Add(Paragraph($"Services: {string.Join(", ", owner.Services)}"));
            panel.Add(Paragraph(owner.Advice));
            panel.Add(Heading($"Affected files · {owner.Files.Length:N0}"));
            panel.Add(Related(Files, owner.Files, n => data.Files[n].Path));
        }
        else
        {
            var file = data.Files[i];
            panel.Add(Heading(Path.GetFileName(file.Path)));
            panel.Add(Paragraph(file.Path));
            panel.Add(ActionButton("Copy path", () => Copy(file.Path)));
            panel.Add(ActionButton("Show in Explorer", () => Reveal(file.Path)));
            panel.Add(Heading($"Reported users · {file.Users.Length:N0}"));
            if (file.Users.Length == 0) panel.Add(Paragraph("Windows reported no process using this file at the time of inspection."));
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
                var pages = Line(Caption($"{start + 1}–{end}"));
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
                button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                AutomationProperties.SetName(button, text);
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
