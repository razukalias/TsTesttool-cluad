using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LoadTestingTool.UI.DataEditor;

public partial class DataEditorWindow
{
    /// <summary>
    /// Tree behaviour: a right-click selects the item and shows the menu that fits it (testcase or step);
    /// Rename edits the name in place; ▲ ▼ buttons beside an item move it.
    /// </summary>
    private void InitTreeMenu()
    {
        if (this.FindControl<TreeView>("Tree") is not { } tree) return;

        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(tree).Properties.IsRightButtonPressed) return;
            var node = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>()?.DataContext;
            if (node is null) return;
            _shell.SelectedNode = node;
            tree.ContextMenu = BuildTreeMenu(tree, node);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        tree.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not Button { Tag: string way, DataContext: { } node }) return;
            if (way == "toggle") { if (node is InstanceNode instance) instance.ToggleAll(); }
            else if (way == "run") _ = _shell.RunNodeAsync(node);
            else if (way == "stop") _shell.StopFor(node);
            else if (way == "status") ShowStatusDetails(node);
            else if (way == "add") _ = AddChildAsync(tree, node);
            else if (way == "config") { if (node is StepNode configStep) _shell.OpenStepConfig(configStep); }
            else _shell.MoveNode(node, way == "up" ? -1 : 1);
            e.Handled = true;
        });

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => _shell.RefreshRunStatus();
        _statusTimer.Start();
        Closed += (_, _) => _statusTimer?.Stop();
        if (this.FindControl<Button>("RunTickedButton") is { } runTicked)
            runTicked.Click += (_, _) => _ = _shell.RunTickedAsync();
        if (this.FindControl<Button>("RunShownButton") is { } runShown)
            runShown.Click += (_, _) => _ = _shell.RunShownAsync();
        if (this.FindControl<TextBox>("InstanceFilterBox") is { } filterBox)
            filterBox.KeyDown += (_, e) => { if (e.Key == Key.Escape) { filterBox.Text = string.Empty; e.Handled = true; } };
        if (this.FindControl<Button>("ToggleAllButton") is { } toggleAll)
        {
            void Refresh() { var open = _shell.AllExpanded; toggleAll.Content = open ? "⊟" : "⊞"; ToolTip.SetTip(toggleAll, open ? "Collapse everything to the instance rows" : "Expand all instances, testcases and steps"); }
            toggleAll.Click += (_, _) => { _shell.SetAllExpanded(!_shell.AllExpanded); Refresh(); };
            toggleAll.PointerEntered += (_, _) => Refresh();
            Refresh();
        }
        tree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is not TextBox { DataContext: { } node }) return;
            if (e.Key == Key.Enter) { _shell.CommitRename(node); e.Handled = true; }
            else if (e.Key == Key.Escape) { _shell.CancelRename(node); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        tree.AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox { DataContext: { } node }) _shell.CommitRename(node);
        });
    }

    private DispatcherTimer? _statusTimer;

    /// <summary>A status icon was clicked: points the run views at the node and brings the matching tab to the front.</summary>
    private void ShowStatusDetails(object node)
    {
        var tab = _shell.OpenStatus(node);
        if (tab is null || this.FindControl<Border>("RightHost")?.Child is not TabControl tabs) return;
        var match = tabs.Items.OfType<TabItem>().FirstOrDefault(t => string.Equals(t.Header?.ToString(), tab, StringComparison.OrdinalIgnoreCase));
        if (match is not null) tabs.SelectedItem = match;
    }

    /// <summary>Removing a step also removes its data columns; when they hold values the person is asked first.</summary>
    private async Task RemoveAfterAskingAsync(StepNode step, Action remove)
    {
        var held = _shell.ColumnsWithData(step);
        if (held.Count > 0 && !await ConfirmWindow.AskAsync(this, "Remove step " + step.Name,
                $"Removing {step.Name} also removes {held.Count} data {(held.Count == 1 ? "column that holds" : "columns that hold")} values: {string.Join(", ", held.Take(6))}{(held.Count > 6 ? ", …" : string.Empty)}. Undo brings them back.", "Remove step and columns")) return;
        remove();
    }

    private ContextMenu? BuildTreeMenu(TreeView tree, object node)
    {
        var menu = new ContextMenu();
        switch (node)
        {
            case InstanceNode instance:
                menu.Items.Add(Item("Add testcase", () => _ = AddChildAsync(tree, node)));
                menu.Items.Add(Item("Duplicate instance…", () => _ = DuplicateInstanceAsync(instance)));
                menu.Items.Add(Item("New instance…", () => _ = NewInstanceAsync()));
                menu.Items.Add(Item("Rename instance…", () => _ = RenameInstanceAsync(instance)));
                menu.Items.Add(Item("Delete instance…", () => _ = DeleteInstanceAsync(instance)));
                menu.Items.Add(Item("Authentication…", () => { if (_shell.EnvironmentSettings is { } central) new AuthenticationWindow(central, instance.Name).Show(this); }));
                break;
            case TestcaseItem:
                menu.Items.Add(Item("Rename", () => BeginTreeRename(tree, node)));
                menu.Items.Add(Item("Duplicate testcase…", () => _shell.OpenTestcasePanel((TestcaseItem)node, delete: false)));
                menu.Items.Add(CopyTestcaseMenu((TestcaseItem)node));
                menu.Items.Add(new Separator());
                menu.Items.Add(AddStepMenu("Add step", node, EditorShellViewModel.StepPlacement.End, "tree-add-step"));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Delete testcase…", () => _shell.OpenTestcasePanel((TestcaseItem)node, delete: true)));
                break;
            case StepNode step:
                menu.Items.Add(Item("⚙  Open step settings", () => _shell.OpenStepConfig(step)));
                var tickedCount = step.IsChosen ? step.Owner.StepNodes.Count(n => n.IsChosen) : 0;
                var who = tickedCount > 1 ? $"{tickedCount} ticked steps" : "step";
                menu.Items.Add(step.IsDisabled ? Item($"Enable {who}", () => _shell.SetStepEnabled(step, true)) : Item($"Disable {who} (the runner skips {(tickedCount > 1 ? "them" : "it")})", () => _shell.SetStepEnabled(step, false)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Rename", () => BeginTreeRename(tree, node)));
                menu.Items.Add(Item("Duplicate step…", () => _shell.OpenDuplicateStepPanel(step)));
                menu.Items.Add(CopyStepMenu(step));
                menu.Items.Add(Item("Add column…", () => { tree.SelectedItem = node; Dispatcher.UIThread.Post(() => _shell.Current?.OpenAddColumnCommand.Execute(null)); }));
                menu.Items.Add(Item("Open template and response body…", () => _ = AddColumnsAsync(step)));
                menu.Items.Add(new Separator());
                menu.Items.Add(AddStepMenu("Add step after", step, EditorShellViewModel.StepPlacement.After, "tree-add-after"));
                if (step.IsControl)
                {
                    menu.Items.Add(AddStepMenu(step.TypeName == "If" ? "Add child step (then)" : "Add child step", step, EditorShellViewModel.StepPlacement.Inside, "tree-add-child"));
                    if (step.TypeName == "If") menu.Items.Add(AddStepMenu("Add child step (else)", step, EditorShellViewModel.StepPlacement.InsideElse, "tree-add-else"));
                }
                menu.Items.Add(NestMenu(step));
                if (step.Depth > 0)
                {
                    var parentName = step.Owner.StepNodes.TakeWhile(n => !ReferenceEquals(n, step)).LastOrDefault(n => n.Depth == step.Depth - 1)?.Name;
                    var outItem = Item(parentName is null ? "Remove from parent" : $"Remove from parent ({parentName})", () => _shell.PutStepInside(step, null, oneLevelOut: true));
                    outItem.Tag = "tree-remove-from-parent";
                    menu.Items.Add(outItem);
                }
                menu.Items.Add(new Separator());
                var inside = step.IsControl ? ChildCount(step) : 0;
                var remove = Item(inside > 0 ? $"Remove step (its {inside} child {(inside == 1 ? "step moves" : "steps move")} out one level)" : "Remove step", () => _ = RemoveAfterAskingAsync(step, () => _shell.RemoveStep(step)));
                remove.Tag = "tree-remove";
                menu.Items.Add(remove);
                if (inside > 0)
                {
                    var removeAll = Item($"Remove step and its {inside} child {(inside == 1 ? "step" : "steps")}", () => _ = RemoveAfterAskingAsync(step, () => _shell.RemoveStepWithChildren(step)));
                    removeAll.Tag = "tree-remove-with-children";
                    menu.Items.Add(removeAll);
                }
                break;
            default:
                return null;
        }
        AddViewAndRunTools(menu);
        return menu;
    }

    /// <summary>The items every tree item shares: view mode, Re-run, Compare runs and Preview request (they act on the selected testcase of the clicked item's instance).</summary>
    private void AddViewAndRunTools(ContextMenu menu)
    {
        if (_shell.Current is not { } editor) return;
        menu.Items.Add(new Separator());
        var modes = new MenuItem { Header = "View mode" };
        for (var i = 0; i < editor.ViewModes.Count; i++)
        {
            var index = i;
            var item = Item((editor.ViewModeIndex == i ? "✓  " : "     ") + editor.ViewModes[i], () => editor.ViewModeIndex = index);
            item.Tag = "view-mode-" + i;
            modes.Items.Add(item);
        }
        modes.Tag = "view-mode-menu";
        menu.Items.Add(modes);
        var rerun = Item("Re-run…", () => OnRerunClick(null, new Avalonia.Interactivity.RoutedEventArgs()), editor.SelectedTestcase is not null);
        rerun.Tag = "tree-rerun";
        menu.Items.Add(rerun);
        var compare = Item("Compare runs…", () => editor.OpenHistoryCommand.Execute(null));
        compare.Tag = "tree-compare";
        menu.Items.Add(compare);
        var preview = Item((editor.PreviewVisible ? "✓  " : "     ") + "Preview request", () => editor.PreviewVisible = !editor.PreviewVisible);
        preview.Tag = "tree-preview";
        menu.Items.Add(preview);
    }

    /// <summary>Opens the Add columns form for one step of the clicked step's instance.</summary>
    /// <summary>"Put inside ▸": the If, While, For and ForEach steps of the testcase (an If also offers its else branch).</summary>
    /// <summary>How many steps sit inside the control step (at any depth): the nodes right after it that are deeper.</summary>
    private static int ChildCount(StepNode step)
    {
        var nodes = step.Owner.StepNodes;
        var at = nodes.IndexOf(step);
        var count = 0;
        for (var i = at + 1; i < nodes.Count && nodes[i].Depth > step.Depth; i++) count++;
        return count;
    }

    /// <summary>"Add step ▸" with one entry per step type; the new step is selected with its name ready to type.</summary>
    private MenuItem AddStepMenu(string header, object context, EditorShellViewModel.StepPlacement placement, string tag)
    {
        var menu = new MenuItem { Header = header, Tag = tag };
        foreach (var type in StepOptions.StepTypes)
        {
            var item = Item(type, () => { if (_shell.AddStepOfType(context, type, placement) is { } node && this.FindControl<TreeView>("Tree") is { } tree) BeginTreeRename(tree, node); });
            item.Tag = tag + "-" + type;
            menu.Items.Add(item);
        }
        return menu;
    }

    private MenuItem NestMenu(StepNode step)
    {
        var menu = new MenuItem { Header = "Put inside" };
        foreach (var control in step.Owner.StepNodes.Where(n => n.IsControl && !ReferenceEquals(n, step)))
        {
            menu.Items.Add(Item($"{control.Name}  ({control.TypeName})", () => _shell.PutStepInside(step, control.Name)));
            if (control.TypeName == "If") menu.Items.Add(Item($"{control.Name}  (else)", () => _shell.PutStepInside(step, control.Name, elseBranch: true)));
        }
        if (step.Depth > 0) menu.Items.Add(Item("Top level", () => _shell.PutStepInside(step, null)));
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No If, While, For or ForEach step here", IsEnabled = false });
        return menu;
    }

    private async Task AddColumnsAsync(StepNode step)
    {
        if (_shell.EditorFor(step) is not { } editor) return;
        await new AddColumnsWindow(editor, step.Name).ShowDialog(this);
    }

    /// <summary>The + on an instance (New testcase) or a testcase (Add step): the dialog with the step types, then the testcase or step as picked.</summary>
    private async Task AddChildAsync(TreeView tree, object parent)
    {
        switch (parent)
        {
            case InstanceNode instance:
            {
                if (instance.CanLoad) _shell.EnsureLoaded(instance);
                var taken = () => (IEnumerable<string>)(instance.Editor?.AllStepNames ?? []);
                var dialog = new StepPlanWindow(newTestcase: true, taken, suggestedTestcase: "Test" + (instance.Testcases.Count + 1));
                await dialog.ShowDialog(this);
                if (dialog.Result is not { } result) return;
                if (await _shell.AddPlannedTestcaseAsync(instance, result.Testcase, result.Steps) is { } node)
                    RecordAfter(node, result.Steps);
                break;
            }
            case TestcaseItem testcase:
            {
                var taken = () => (IEnumerable<string>)(_shell.EditorForTestcase(testcase)?.AllStepNames ?? []);
                var dialog = new StepPlanWindow(newTestcase: false, taken);
                await dialog.ShowDialog(this);
                if (dialog.Result is not { } result || result.Steps.Count == 0) return;
                if (_shell.AddPlannedStep(testcase, result.Steps[0]) is { } step && result.Steps[0].RecordAfter && LoadTestingTool.Editing.StepPlan.CanRecord(result.Steps[0].Type))
                    StartRecording(step.Name);
                break;
            }
        }
    }

    /// <summary>The first step of a new testcase that asked to be recorded after creating.</summary>
    private void RecordAfter(TestcaseItem testcase, IReadOnlyList<LoadTestingTool.Editing.PlannedStep> plan)
    {
        var at = plan.ToList().FindIndex(p => p.RecordAfter && LoadTestingTool.Editing.StepPlan.CanRecord(p.Type));
        if (at >= 0 && at < testcase.StepNodes.Count) StartRecording(testcase.StepNodes[at].Name);
    }

    /// <summary>Selects the step and presses its Record (or Edit recording, when the step already has a script with its start address) as soon as its form is shown.</summary>
    internal void StartRecording(string stepName)
    {
        var node = _shell.Instances.SelectMany(i => i.Testcases).SelectMany(t => t.StepNodes).FirstOrDefault(n => n.Name.Equals(stepName, StringComparison.OrdinalIgnoreCase) && ReferenceEquals(n.Owner, _shell.Current?.SelectedTestcase))
            ?? _shell.Instances.SelectMany(i => i.Testcases).SelectMany(t => t.StepNodes).FirstOrDefault(n => n.Name.Equals(stepName, StringComparison.OrdinalIgnoreCase));
        if (node is null) return;
        if (_shell.Current is { } editor) editor.ShowSteps = true;
        _shell.SelectedNode = node;
        var tries = 0;
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            var buttons = this.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            var button = buttons.FirstOrDefault(b => Equals(b.Tag, "browser-edit-recording") && HasScript()) ?? buttons.FirstOrDefault(b => Equals(b.Tag, "browser-record") || Equals(b.Tag, "desktop-record"));
            if (button is not null) { timer.Stop(); button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
            else if (++tries > 20) { timer.Stop(); _shell.Current?.Notify($"Open {stepName} and press Record to record it.", false); }
        };
        timer.Start();
        bool HasScript() => _shell.Current?.FocusedStep is { } step && step.Row.Get("templetsource").Trim().Length > 0;
    }

    /// <summary>Copy testcase to ▸ another instance.</summary>
    private MenuItem CopyTestcaseMenu(TestcaseItem testcase)
    {
        var menu = new MenuItem { Header = "Copy to instance" };
        var owner = _shell.Instances.FirstOrDefault(i => i.Testcases.Contains(testcase));
        foreach (var instance in _shell.Instances.Where(i => !ReferenceEquals(i, owner)))
            menu.Items.Add(Item(instance.Name, () => _ = _shell.CopyTestcaseToAsync(testcase, instance)));
        if (menu.Items.Count == 0) { menu.Items.Add(new MenuItem { Header = "No other instance", IsEnabled = false }); }
        return menu;
    }

    /// <summary>Copy step to ▸ instance ▸ testcase; an instance's testcases are read when its submenu opens.</summary>
    private MenuItem CopyStepMenu(StepNode step)
    {
        var menu = new MenuItem { Header = "Copy to instance" };
        foreach (var instance in _shell.Instances)
        {
            var entry = new MenuItem { Header = instance.Name };
            entry.Items.Add(new MenuItem { Header = "…", IsEnabled = false });
            entry.SubmenuOpened += (_, _) =>
            {
                _shell.EnsureLoaded(instance);
                entry.Items.Clear();
                var testcases = instance.Testcases.ToList();
                // clicking a testcase copies the step there with its values; the same list under "Without values" copies the columns only
                foreach (var testcase in testcases)
                {
                    var tc = testcase;
                    var choice = Item(tc.Title, () => _ = _shell.CopyStepToAsync(step, instance, tc, true));
                    choice.Tag = "copy-step-values";
                    entry.Items.Add(choice);
                }
                if (testcases.Count > 0)
                {
                    entry.Items.Add(new Separator());
                    var empty = new MenuItem { Header = "Without values (columns only)", Tag = "copy-step-empty" };
                    foreach (var testcase in testcases)
                    {
                        var tc = testcase;
                        empty.Items.Add(Item(tc.Title, () => _ = _shell.CopyStepToAsync(step, instance, tc, false)));
                    }
                    entry.Items.Add(empty);
                }
                if (entry.Items.Count == 0) entry.Items.Add(new MenuItem { Header = instance.HasError ? "Could not be opened" : "No testcases", IsEnabled = false });
            };
            menu.Items.Add(entry);
        }
        return menu;
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void BeginTreeRename(TreeView tree, object node)
    {
        _shell.BeginRename(node);
        Dispatcher.UIThread.Post(() =>
        {
            var box = tree.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => ReferenceEquals(t.DataContext, node) && t.IsVisible);
            if (box is null) return;
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Background);
    }

    private void OnAddEnvironmentClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (this.FindControl<TextBox>("NewEnvironmentBox") is not { } box) return;
        if (_shell.AddEnvironment(box.Text) is null) box.Text = string.Empty;
    }

    private void OnRemoveEnvironmentClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name }) _shell.RemoveEnvironment(name);
    }
}
