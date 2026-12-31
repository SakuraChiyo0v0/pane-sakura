using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Pane.Localization;
using Pane.Services;
using Pane.Settings;
using Pane.Views.Controls;
using Windows.Foundation;
using Windows.System;

namespace Pane.Views;

public sealed partial class SettingsView
{
    bool smartPageOpen, smartEdit, smartPicking;
    SuperSmartRule? smartDraft;
    string smartSample = "";
    string? smartFocusHandle;

    void LeaveSmartPage()
    {
        smartPageOpen = smartEdit = smartPicking = false;
        smartDraft = null;
        smartFocusHandle = null;
        smartSample = "";
        if (revealKey == "smart-rule") revealKey = null;
    }

    void SetSmartEnabled(bool enabled)
    {
        SaveSuper(p => p with { SmartEnabled = enabled, SmartRules = SuperSmartActions.Rules(p) });
    }

    void SaveSmartRules(Func<SuperSmartRule[],SuperSmartRule[]> change)
    {
        SaveSuper(p => p with { SmartRules = change(SuperSmartActions.Rules(p)) });
        Render();
    }

    void EditSmart(SuperSmartRule? rule, bool fresh = false)
    {
        smartDraft = rule;
        smartEdit = fresh;
        smartPicking = false;
        smartSample = "";
        if (rule != null) revealKey = "smart-rule";
        Render();
    }

    void RenderSmartPage(SuperPanelSettings panel)
    {
        SectionTitle.Visibility = Visibility.Collapsed;
        SectionDesc.Text = Strings.Smart_Description;
        var path = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        path.Children.Add(Button(Strings.Settings_SuperPanel, null, () => { LeaveSmartPage(); Render(true); }));
        path.Children.Add(new PaneIcon { Glyph = "chev-r", Width = 14, Height = 14, Foreground = DescProto.Foreground });
        path.Children.Add(Text(Strings.Smart_Title, SectionTitle));
        SmartHeader.Children.Add(path);
        var master = Switch(panel.SmartEnabled, SetSmartEnabled);
        master.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(master, Strings.Smart_Title);
        SmartHeader.Children.Add(master);

        var rules = SuperSmartActions.Rules(panel);
        var rows = new List<FrameworkElement>();
        var headers = new List<FrameworkElement>();
        foreach (var rule in rules)
        {
            bool open = smartDraft?.Id == rule.Id;
            var toggle = Switch(rule.Enabled, on =>
            {
                if (smartDraft?.Id == rule.Id) smartDraft = smartDraft with { Enabled = on };
                SaveSmartRules(all => all.Select(x => x.Id == rule.Id ? x with { Enabled = on } : x).ToArray());
            });
            AutomationProperties.SetName(toggle, rule.Name);
            var handle = RuleHandle(rule, headers);
            var expand = IconButton(open ? "chev-d" : "chev-r", rule.Name, () =>
            {
                if (open) Collapse("smart-rule", () => EditSmart(null));
                else EditSmart(rule);
            });
            var description = SuperSmartActions.Description(rule);
            if (!string.IsNullOrWhiteSpace(rule.Program)) description += " · " + Path.GetFileName(rule.Program);
            var row = ListRow(handle, Text(rule.Name, LabelProto), description, false, toggle, expand);
            headers.Add(row);
            rows.Add(row);
            if (open) rows.Add(Reveal("smart-rule", [SmartEditor(smartDraft!, false)]));
        }
        if (smartDraft != null && !rules.Any(r => r.Id == smartDraft.Id))
            rows.Add(Reveal("smart-rule", [SmartEditor(smartDraft, true)]));
        else if (rules.Length < SuperSmartRule.Limit)
            rows.Add(AddRow(Button(Strings.Smart_Add, "plus", () =>
                EditSmart(new SuperSmartRule(SuperActionCatalog.NewCustomId(), "", "regex"), true))));
        Group(null, rows.ToArray(), Strings.Smart_Hint);
        RenderSmartSync();
    }

    // 仅在拖动手柄时捕获指针，编辑框的选字、开关和滚动不触发排序。
    FrameworkElement RuleHandle(SuperSmartRule rule, List<FrameworkElement> headers)
    {
        var grip = new Border { Width = 26, Height = 32, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new PaneIcon { Glyph = "grip", Width = 16, Height = 16, Foreground = IconProto.Foreground },
            IsTabStop = true };
        AutomationProperties.SetName(grip, rule.Name + " " + Strings.Smart_Move);
        ToolTipService.SetToolTip(grip, Strings.Smart_Move);
        if (smartFocusHandle == rule.Id)
        {
            smartFocusHandle = null;
            grip.Loaded += (_, _) =>
            {
                if (grip.Focus(FocusState.Keyboard)) grip.StartBringIntoView();
            };
        }
        int from = headers.Count, to = from;
        bool captured = false;
        void Move(int destination, bool keyboard = false)
        {
            if (destination == from || destination < 0 || destination >= headers.Count) return;
            if (keyboard) smartFocusHandle = rule.Id;
            SaveSmartRules(all =>
            {
                if (from >= all.Length || destination >= all.Length || all[from].Id != rule.Id) return all;
                var list = all.ToList();
                list.RemoveAt(from);
                list.Insert(destination, all[from]);
                return list.ToArray();
            });
        }
        grip.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Up or VirtualKey.Down)) return;
            Move(from + (e.Key == VirtualKey.Up ? -1 : 1), keyboard: true);
            e.Handled = true;
        };
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            captured = grip.CapturePointer(e.Pointer);
            e.Handled = captured;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!captured) return;
            var y = e.GetCurrentPoint(Body).Position.Y;
            double best = double.MaxValue;
            for (int i = 0; i < headers.Count; i++)
            {
                var header = headers[i];
                var mid = header.TransformToVisual(Body).TransformPoint(new Point(0, header.ActualHeight / 2)).Y;
                if (Math.Abs(mid - y) < best) { best = Math.Abs(mid - y); to = i; }
            }
            for (int i = 0; i < headers.Count; i++) headers[i].Opacity = i == to ? 0.55 : 1;
        };
        grip.PointerCaptureLost += (_, _) =>
        {
            captured = false;
            foreach (var header in headers) header.Opacity = 1;
            to = from;
        };
        grip.PointerReleased += (_, e) =>
        {
            if (!captured) return;
            int destination = to;
            grip.ReleasePointerCapture(e.Pointer);
            Move(destination);
        };
        return grip;
    }

    FrameworkElement SmartEditor(SuperSmartRule rule, bool fresh)
    {
        bool Current() => smartPageOpen && smartDraft?.Id == rule.Id;
        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(14, 12, 14, 12) };
        var status = new ContentControl();
        var error = new ContentControl();
        void Test()
        {
            if (smartDraft == null || !Current() || smartSample.Length == 0) { status.Content = null; return; }
            var result = SuperRuleEngine.Test(smartDraft, smartSample, out var captures);
            var missing = result == SuperMatchStatus.Yes && smartDraft.Actions.Any(id =>
                app.Store.Current.SuperPanel.Custom(id) is { } a && !SuperOpenTarget.CapturesAvailable(a, captures));
            if (missing) { status.Content = Status(false, Strings.Smart_MissingGroup); return; }
            status.Content = Status(result == SuperMatchStatus.Yes, result switch
            {
                SuperMatchStatus.Yes => Strings.Smart_Yes,
                SuperMatchStatus.Invalid => Strings.Smart_Invalid,
                SuperMatchStatus.Timeout => Strings.Smart_Timeout,
                SuperMatchStatus.TooLong => Strings.Smart_TooLong,
                _ => Strings.Smart_No
            });
        }
        if (smartEdit)
        {
            var name = Field(Strings.Common_Name, 220);
            name.MaxLength = 40;
            name.Text = rule.Name;
            name.TextChanged += (_, _) => { if (Current()) smartDraft = smartDraft! with { Name = name.Text }; };
            panel.Children.Add(FormLine(Strings.Common_Name, Wrap(name)));
            var kinds = new ComboBox { MinWidth = 176, SelectedIndex = -1 };
            foreach (var kind in SuperRuleEngine.Kinds) kinds.Items.Add(SuperSmartActions.Label(kind));
            kinds.SelectedIndex = Array.IndexOf(SuperRuleEngine.Kinds, rule.Kind);
            kinds.SelectionChanged += (_, _) =>
            {
                if (kinds.SelectedIndex < 0 || smartDraft == null || !Current()) return;
                smartDraft = smartDraft with { Kind = SuperRuleEngine.Kinds[kinds.SelectedIndex] };
                Render();
            };
            panel.Children.Add(FormLine(Strings.Smart_Match, kinds));
            if (rule.Kind is "regex" or "contains")
            {
                var pattern = Field(SuperSmartActions.Label(rule.Kind), double.NaN);
                pattern.TextWrapping = TextWrapping.Wrap;
                pattern.MinHeight = pattern.Height;
                pattern.Height = double.NaN;
                pattern.MaxHeight = 96;
                pattern.MaxLength = SuperSmartRule.PatternLimit;
                pattern.Text = rule.Pattern ?? "";
                pattern.TextChanged += (_, _) =>
                {
                    if (Current()) smartDraft = smartDraft! with { Pattern = pattern.Text };
                    Test();
                };
                var input = Wrap(pattern);
                panel.Children.Add(FormLine(Strings.Smart_Pattern, input));
                input.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (rule.Kind == "regex") panel.Children.Add(Text(Strings.Smart_Capture, DescProto));
            }
            var programs = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            programs.Children.Add(Button(string.IsNullOrEmpty(rule.Program) ? Strings.Smart_All : Path.GetFileName(rule.Program), "app", async () =>
            {
                if (await PickProgram() is not { } exe || smartDraft?.Id != rule.Id) return;
                smartDraft = smartDraft with { Program = exe };
                Render();
            }));
            if (!string.IsNullOrEmpty(rule.Program)) programs.Children.Add(IconButton("close", Strings.Smart_All, () =>
            {
                if (!Current()) return;
                smartDraft = smartDraft! with { Program = null };
                Render();
            }));
            panel.Children.Add(FormLine(Strings.Smart_Program, programs));
            panel.Children.Add(FormLine(Strings.Smart_Stop, Switch(rule.Stop, v => { if (Current()) smartDraft = smartDraft! with { Stop = v }; })));
        }

        var added = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
        foreach (var id in rule.Actions)
        {
            var info = SuperSmartActions.Resolve(id, app.Store.Current);
            var chip = Button(info?.Name ?? Strings.Smart_Disabled, info?.Glyph, () =>
            {
                if (!Current()) return;
                smartDraft = smartDraft! with { Actions = [.. smartDraft!.Actions.Where(x => x != id)] };
                Render();
            });
            ToolTipService.SetToolTip(chip, Strings.Common_Remove);
            added.Children.Add(chip);
        }
        if (rule.Actions.Length < SuperSmartRule.ActionsLimit)
            added.Children.Add(Button(Strings.Smart_AddAction, "plus", () => { smartPicking = !smartPicking; Render(); }));
        panel.Children.Add(FormLine(Strings.Smart_Actions, added));
        if (smartPicking && rule.Actions.Length < SuperSmartRule.ActionsLimit)
        {
            var pool = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            var s = app.Store.Current;
            var choices = SuperRuleEngine.Tools.Select(x => SuperSmartActions.Resolve(SuperRuleEngine.Prefix + x, s)!)
                .Append(SuperSmartActions.Resolve(SuperSmartActions.Open, s)!)
                .Concat(SuperActionCatalog.Candidates(s, SuperScene.Text, includeCaptures: true));
            var pinned = s.SuperPanel.TextActionIds(s.Ai.Actions.Select(a => a.Id)).Take(SuperLayout.Columns).ToHashSet();
            foreach (var info in choices.Where(x => !rule.Actions.Contains(x.Id) &&
                (!pinned.Contains(x.Id) || x.Custom is { } c && !SuperOpenTarget.CapturesAvailable(c, null))))
                pool.Children.Add(Button(info.Name, info.Glyph, () =>
                {
                    if (!Current()) return;
                    smartDraft = smartDraft! with { Actions = [.. smartDraft!.Actions, info.Id] };
                    smartPicking = false;
                    Render();
                }));
            panel.Children.Add(FormLine("", pool));
            if (pinned.Count > 0) panel.Children.Add(Text(Strings.Smart_Pinned, DescProto));
        }
        var sample = Field(Strings.Smart_TestHint, 238);
        sample.AcceptsReturn = true;
        sample.TextWrapping = TextWrapping.Wrap;
        sample.Height = 48;
        sample.MaxLength = SuperRuleEngine.TextLimit + 1;
        sample.Text = smartSample;
        sample.TextChanged += (_, _) => { if (Current()) { smartSample = sample.Text; Test(); } };
        var preview = new WrapPanel { HorizontalSpacing = 10, VerticalSpacing = 4 };
        preview.Children.Add(Wrap(sample));
        preview.Children.Add(status);
        panel.Children.Add(FormLine(Strings.Smart_Test, preview));
        Test();

        var footer = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
        if (!smartEdit) footer.Children.Add(Button(Strings.Smart_Advanced, "pencil", () => { smartEdit = true; Render(); }));
        var save = Button(Strings.Common_Save, "check", () =>
        {
            if (!Current() || smartDraft is not { } value) return;
            if (!SuperRuleEngine.Valid(value)) { error.Content = Status(false, Strings.Smart_Invalid); return; }
            if (string.IsNullOrWhiteSpace(value.Name) || value.Actions.Length == 0)
            { error.Content = Status(false, Strings.Smart_Missing); return; }
            if (value.Actions.Any(id => app.Store.Current.SuperPanel.Custom(id) is { } a && !SuperRuleEngine.Supplies(value, a)))
            { error.Content = Status(false, Strings.Smart_MissingGroup); return; }
            value = value with { Name = value.Name.Trim(), Pattern = value.Kind is "regex" or "contains" ? value.Pattern : null };
            smartDraft = null;
            smartSample = "";
            SaveSmartRules(all => fresh ? [.. all, value] : all.Select(x => x.Id == value.Id ? value : x).ToArray());
        });
        AutomationProperties.SetAutomationId(save, "SmartRuleSave");
        footer.Children.Add(save);
        var cancel = Button(Strings.Common_Cancel, null, () => EditSmart(null));
        AutomationProperties.SetAutomationId(cancel, "SmartRuleCancel");
        footer.Children.Add(cancel);
        if (!fresh) footer.Children.Add(IconButton("trash", Strings.Common_Remove, () =>
        {
            smartDraft = null;
            smartSample = "";
            SaveSmartRules(all => all.Where(x => x.Id != rule.Id).ToArray());
        }));
        panel.Children.Add(FormLine("", footer));
        panel.Children.Add(error);
        return panel;
    }
}
