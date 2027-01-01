using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Owner(uint Pid, long Started, string Name, string? Image, string Kind,
        string[] Services, string Advice, int[] Files);
    private sealed record CheckedFile(string Path, int[] Users);
    private sealed record Report(Owner[] Processes, CheckedFile[] Files, int InUse, string[] Issues,
        int IssueCount, bool Stopped);

    private sealed class Inspection
    {
        public readonly TextBlock Status = Label("");
        public readonly TextBlock Note = Caption("");
        public readonly CheckBox Repeat = new() { Content = "Refresh every 10 s", MinWidth = 0 };
        public readonly ProgressBar Progress = new() { IsIndeterminate = true };
        public readonly Button Recheck = new() { Content = "Recheck" };
        public readonly Panel Stop = RustyUi.Toolbar();
        public readonly Button Clear = new() { Content = "Clear selection" };
        public readonly Button Review = new() { Content = "Review issues", Visibility = Visibility.Collapsed };
        public readonly TextBox Search = new();
        public readonly Button Reset = IconButton("\uE711", "Clear search and filters");
        public readonly ListView List = new();
        public readonly Border Results = new() { Style = StyleFor("Card"), Padding = new Thickness(8) };
        public readonly ScrollViewer Empty = new();
        public readonly StackPanel Details = new() { Spacing = 10 };
        public readonly ScrollViewer Reader = new();
        public readonly TextBlock Count = Caption("");
        public readonly Panel Pager = RustyUi.Toolbar();
        public readonly Button Previous = IconButton("\uE76B", "Previous results");
        public readonly Button Next = IconButton("\uE76C", "Next results");
        public int[] Matches = [];
        public int Page;
        public int Selected = -1;
    }

    private const int Processes = 0, Files = 1, Selection = 2, PageSize = 64;
    private readonly Inspection[] views = [new(), new(), new()];
    private readonly List<string> roots = [];
    private readonly HashSet<string> folderInputs = [];
    private readonly CheckBox onlyBusy = new() { Content = "In use only", MinWidth = 0 };
    private readonly Button removeInput = new() { Content = "Remove" };
    private readonly StackPanel issues = new() { Spacing = 8 };
    private readonly DispatcherTimer autoRefresh = new() { Interval = TimeSpan.FromSeconds(10) };
    private Report? report;
    private string? checkedAt;
    private string? checking;
    private double? percent;
    private bool repeat, rebuilding, editingSelection;
    private TaskCompletionSource? pending;

    private static TextBlock Paragraph(string text) => new()
    {
        Text = text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap
    };

    private static void Put(Grid grid, FrameworkElement item, bool fill = false)
    {
        Grid.SetRow(item, grid.RowDefinitions.Count);
        grid.RowDefinitions.Add(new RowDefinition { Height = fill ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        grid.Children.Add(item);
    }

    private void BuildPages()
    {
        ReceivePathsAsync = inputs => AddInputs(() => Task.FromResult(inputs), true);
        CanClosePreviewAsync = async () =>
        {
            if (editingSelection)
            {
                Notify("Wait for the selection to finish loading.", InfoBarSeverity.Warning);
                return false;
            }
            if (pending is { } work)
            {
                await StopInspection();
                await work.Task;
            }
            return true;
        };
        MakeView(Processes, "Processes", "\uE9D9", "Search by app, PID, service or file");
        MakeView(Files, "Files", "\uE8A5", "Search checked paths or app names");
        MakeView(Selection, "Selection", "\uE8B7", "Search selected files and folders");
        onlyBusy.Checked += (_, _) => Filter(Files);
        onlyBusy.Unchecked += (_, _) => Filter(Files);
        autoRefresh.Tick += async (_, _) =>
        {
            if (repeat && !editingSelection && !hostDialog && !hostCheckingClose && pending == null)
                await GuardAsync(Inspect);
        };
        Root.AllowDrop = true;
        Root.DragOver += (_, args) =>
        {
            if (editingSelection || hostDialog || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = "Inspect with Lock";
            args.Handled = true;
        };
        Root.Drop += async (_, args) =>
        {
            if (editingSelection || hostDialog || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.Handled = true;
            var deferral = args.GetDeferral();
            string[] paths = [];
            try
            {
                await GuardAsync(async () => paths = (await args.DataView.GetStorageItemsAsync()).Select(x => x.Path).ToArray());
            }
            finally { deferral.Complete(); }
            if (paths.Length > 0) await GuardAsync(() => AddInputs(() => Task.FromResult(paths)));
        };
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, async () => await GuardAsync(() => Pick(false)));
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, async () => await GuardAsync(() => Pick(true)));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            views[hostIndex].Search.Focus(FocusState.Keyboard);
            views[hostIndex].Search.SelectAll();
        });
        AddAccelerator(VirtualKey.F5, VirtualKeyModifiers.None, async () => await GuardAsync(Inspect));
        AddAccelerator(VirtualKey.Delete, VirtualKeyModifiers.None, async () =>
        {
            if (hostIndex == Selection && views[Selection].Search.FocusState == FocusState.Unfocused)
                await GuardAsync(() => Remove(false));
        });
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, async () =>
        {
            var search = views[hostIndex].Search;
            if (search.FocusState != FocusState.Unfocused && search.Text.Length > 0) search.Text = "";
            else await GuardAsync(StopInspection);
        });
        UpdateViews();
    }

    private void MakeView(int index, string title, string glyph, string placeholder)
    {
        var view = views[index];
        var addFiles = ActionButton("Add files", () => Pick(false), true);
        var addFolders = ActionButton("Add folders", () => Pick(true));
        var stop = ActionButton("Stop", StopInspection);
        ToolTipService.SetToolTip(addFiles, "Add local files (Ctrl+O)");
        ToolTipService.SetToolTip(addFolders, "Add local folders (Ctrl+Shift+O)");
        ToolTipService.SetToolTip(view.Recheck, "Inspect the current selection (F5)");
        ToolTipService.SetToolTip(stop, "Stop inspection and automatic refresh (Esc)");
        ToolTipService.SetToolTip(view.Clear, "Clear all inputs and results without deleting files");
        view.Recheck.Click += async (_, _) => await GuardAsync(Inspect);
        view.Clear.Click += async (_, _) => await GuardAsync(() => Remove(true));
        view.Stop.Children.Add(stop);
        view.Review.Click += (_, _) => ReviewSelection();
        view.Repeat.Click += (_, _) => SetRepeat(view.Repeat.IsChecked == true);
        var grid = new Grid { RowSpacing = 10 };
        view.Status.TextWrapping = view.Note.TextWrapping = TextWrapping.Wrap;
        view.Status.TextTrimming = view.Note.TextTrimming = TextTrimming.None;
        var status = new StackPanel { Spacing = 3, Children = { view.Status, view.Note } };
        var live = Row(new FontIcon { Glyph = "\uE72E", FontSize = 18 }, status, RustyUi.Toolbar(view.Review, view.Repeat));
        var summary = Card(new StackPanel { Spacing = 6, Children = { live, view.Progress } });
        summary.Padding = new Thickness(14, 9, 14, 9);
        Put(grid, summary);
        AutomationProperties.SetName(view.Progress, "File inspection progress");
        view.Search.PlaceholderText = placeholder;
        AutomationProperties.SetName(view.Search, placeholder);
        ToolTipService.SetToolTip(view.Search, $"{placeholder} (Ctrl+F)");
        AutomationProperties.SetName(view.List, title);
        AutomationProperties.SetName(view.Reader, $"{title} details");
        view.Search.TextChanged += (_, _) => Filter(index);
        var actions = RustyUi.Toolbar();
        if (index == Files) actions.Children.Add(onlyBusy);
        if (index == Selection)
        {
            removeInput.Click += async (_, _) => await GuardAsync(() => Remove(false));
            ToolTipService.SetToolTip(removeInput, "Remove this input from the selection (Delete)");
            actions.Children.Add(removeInput);
        }
        view.Reset.Click += (_, _) => { view.Search.Text = ""; if (index == Files) onlyBusy.IsChecked = false; };
        actions.Children.Add(view.Reset);
        Put(grid, Row(new FontIcon { Glyph = "\uE721", FontSize = 16 }, view.Search, actions));
        var list = new Grid { RowSpacing = 4 };
        Put(list, ResultHeader(index));
        Put(list, view.List, true);
        view.Previous.Click += (_, _) => Page(index, -1);
        view.Next.Click += (_, _) => Page(index, 1);
        view.Pager.Children.Add(view.Previous);
        view.Pager.Children.Add(view.Next);
        view.Count.VerticalAlignment = VerticalAlignment.Center;
        Put(list, Row(new Grid(), view.Count, view.Pager));
        view.Results.Child = list;
        var results = new Grid { Children = { view.Results, view.Empty } };
        view.Reader.Content = view.Details;
        var detail = Card(view.Reader);
        const double breakpoint = 680;
        var split = RustyUi.Pair(results, detail, breakpoint, 1.25);
        var workspace = new ScrollViewer { Content = split };
        workspace.SizeChanged += (_, args) =>
        {
            var size = args.NewSize;
            results.Height = detail.Height = Math.Max(216, size.Width < breakpoint ? (size.Height - 12) / 2 : size.Height);
        };
        Put(grid, workspace, true);
        view.List.SelectionChanged += (_, _) =>
        {
            if (rebuilding) return;
            view.Selected = view.List.SelectedItem is ListViewItem { Tag: int selected } ? selected : -1;
            ShowDetail(index);
        };
        var scope = Caption("Windows reports file use, not necessarily an exclusive lock. Other locks and permission problems can go undetected.");
        scope.TextWrapping = TextWrapping.Wrap;
        scope.TextTrimming = TextTrimming.None;
        Put(grid, scope);
        AddPage(title, glyph, grid, commands: RustyUi.Toolbar(addFiles, addFolders, view.Recheck, view.Stop, view.Clear));
    }

    private Task Pick(bool folder) => AddInputs(async () =>
    {
        if (folder)
        {
            var folders = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
            return (await folders.PickMultipleFoldersAsync()).Select(f => f.Path).ToArray();
        }
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        return files.Select(f => f.Path).ToArray();
    });

    private async Task<bool> StopForChange()
    {
        if (pending is not { } work) return true;
        if (!await ConfirmAsync("Change selection?", "Stop the current inspection and clear its results? No files will be changed.", "Stop and change"))
            return false;
        await StopInspection();
        await work.Task;
        return !hostClosing;
    }

    private async Task AddInputs(Func<Task<string[]>> choose, bool handoff = false)
    {
        if (editingSelection) throw new InvalidOperationException("Finish the current selection first.");
        editingSelection = true;
        try
        {
            var paths = await choose();
            if (paths.Length == 0 || hostClosing) return;
            var request = new { op = "checkInputs", paths, existing = roots.ToArray(), handoff };
            var additions = await CallAsync(request);
            if (additions.GetArrayLength() == 0)
            {
                Notify("These inputs are already selected. Choose Recheck to inspect again.");
                return;
            }
            if (pending != null)
            {
                if (!await StopForChange()) return;
                additions = await CallAsync(request);
            }
            if (handoff) SetRepeat(false);
            foreach (var row in additions.EnumerateArray())
            {
                string path = row.GetProperty("path").GetString()!;
                roots.Add(path);
                if (row.GetProperty("folder").GetBoolean()) folderInputs.Add(path);
            }
            ResetReport();
            GoTo(handoff ? Selection : Processes);
        }
        finally { editingSelection = false; }
        if (handoff) Notify("Selection ready. Choose Recheck or press F5 to inspect with Windows Restart Manager.");
        else await Inspect();
    }

    private async Task Remove(bool all)
    {
        if (editingSelection || roots.Count == 0) return;
        int selected = views[Selection].Selected;
        if (!all && (selected < 0 || selected >= roots.Count)) throw new InvalidOperationException("Select an input to remove.");
        bool wasInspected = pending != null || report != null;
        editingSelection = true;
        try
        {
            if (!await StopForChange()) return;
            if (all) { roots.Clear(); folderInputs.Clear(); }
            else
            {
                folderInputs.Remove(roots[selected]);
                roots.RemoveAt(selected);
            }
            if (roots.Count == 0) SetRepeat(false);
            ResetReport();
        }
        finally { editingSelection = false; }
        if (wasInspected && roots.Count > 0) await Inspect();
    }

    private void ResetReport()
    {
        report = null;
        checkedAt = null;
        rebuilding = true;
        try
        {
            onlyBusy.IsChecked = false;
            foreach (var view in views)
            {
                view.Search.Text = "";
                view.Selected = -1;
                view.Page = 0;
            }
        }
        finally { rebuilding = false; }
        UpdateViews();
    }

    private void SetRepeat(bool enable)
    {
        repeat = enable && roots.Count > 0;
        foreach (var page in views) page.Repeat.IsChecked = repeat;
        autoRefresh.Stop();
        if (repeat && pending == null) autoRefresh.Start();
    }

    private async Task StopInspection()
    {
        SetRepeat(false);
        if (pending == null) return;
        checking = "Stopping after the current operation…";
        UpdateStatus();
        await CallAsync(new { op = "stop" });
    }

    private async Task Inspect()
    {
        if (pending != null || editingSelection || hostCheckingClose || hostClosing) return;
        if (roots.Count == 0) throw new InvalidOperationException("Add files or a folder to inspect first.");
        autoRefresh.Stop();
        pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        checking = "Preparing inspection…";
        percent = null;
        UpdateStatus();
        try
        {
            await CallAsync(new { op = "scan", paths = roots.ToArray() });
            while (true)
            {
                var data = await CallAsync(new { op = "poll" });
                if (data.GetProperty("finished").GetBoolean())
                {
                    var next = data.Deserialize<Report>(JsonSerializerOptions.Web)
                        ?? throw new InvalidDataException("Incomplete inspection result.");
                    if (report != null && views[Processes].Selected >= 0)
                    {
                        var last = report.Processes[views[Processes].Selected];
                        views[Processes].Selected = Array.FindIndex(next.Processes, p => p.Pid == last.Pid && p.Started == last.Started);
                    }
                    if (report != null && views[Files].Selected >= 0)
                    {
                        string last = report.Files[views[Files].Selected].Path;
                        views[Files].Selected = Array.FindIndex(next.Files, f => f.Path == last);
                    }
                    report = next;
                    if (next.Stopped) SetRepeat(false);
                    checkedAt = DateTime.Now.ToString("T");
                    UpdateViews();
                    return;
                }
                checking = data.GetProperty("status").GetString();
                percent = data.GetProperty("percent").ValueKind == JsonValueKind.Number ? data.GetProperty("percent").GetDouble() : null;
                UpdateStatus();
                await Task.Delay(180);
            }
        }
        catch
        {
            SetRepeat(false);
            throw;
        }
        finally
        {
            checking = null;
            pending.SetResult();
            pending = null;
            UpdateStatus();
            if (repeat && !hostCheckingClose) autoRefresh.Start();
        }
    }

    private void UpdateStatus()
    {
        string summary = roots.Count == 0 ? "Inspect file use" : $"{roots.Count:N0} selected · Recheck to inspect";
        string note = "Read-only inspection with Windows Restart Manager";
        if (report is { } data)
        {
            string prefix = data.Stopped ? "Stopped · " : data.IssueCount > 0 ? "Partial · " : "";
            summary = $"{prefix}Files in use: {data.InUse:N0} / {data.Files.Length:N0} · Processes: {data.Processes.Length:N0}";
            note = $"Checked {checkedAt} · Selected: {roots.Count:N0} · Issues: {data.IssueCount:N0}";
        }
        foreach (var page in views)
        {
            page.Status.Text = checking ?? summary;
            page.Note.Text = checking != null && report != null ? $"Showing previous results · {checkedAt}" : note;
            page.Recheck.Visibility = ShowIf(pending == null);
            page.Stop.Visibility = page.Progress.Visibility = ShowIf(pending != null);
            page.Progress.IsIndeterminate = !percent.HasValue;
            page.Progress.Value = percent ?? 0;
            page.Review.Visibility = ShowIf(page != views[Selection] && report is { IssueCount: > 0 } or { Stopped: true });
            page.Review.Content = report is { IssueCount: > 0 } ? "Review issues" : "Review selection";
            page.Clear.IsEnabled = page.Recheck.IsEnabled = page.Repeat.IsEnabled = roots.Count > 0;
        }
    }

    partial void OnPreviewClosed() => autoRefresh.Stop();
}
