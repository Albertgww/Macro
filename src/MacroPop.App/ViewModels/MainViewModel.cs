using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using MacroPop.App.Services;
using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Overlay.Theme;
using MacroPop.Storage;
using Microsoft.Win32;

namespace MacroPop.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public const string AllGroups = "(all groups)";
    private const string FileFilter = "MacroPop files (*.macropop.json)|*.macropop.json|JSON (*.json)|*.json";

    private Macro? _selectedMacro;
    private MacroStep? _selectedStep;
    private Profile? _selectedProfile;
    private string _searchText = "";
    private string _groupFilter = AllGroups;
    private string _newStepKind = "Key";
    private bool _syncingSteps;
    private IReadOnlyList<string> _lastProfileModes = Array.Empty<string>();
    private IReadOnlyList<string> _lastMacroModes = Array.Empty<string>();

    public MainViewModel(AppController controller)
    {
        Controller = controller;
        Macros = new ObservableCollection<Macro>(Config.Macros);
        Profiles = new ObservableCollection<Profile>(Config.Profiles);
        MacrosView = CollectionViewSource.GetDefaultView(Macros);
        MacrosView.SortDescriptions.Add(new SortDescription(nameof(Macro.Order), ListSortDirection.Ascending));
        MacrosView.Filter = FilterMacro;
        Current = this;
        Steps.CollectionChanged += OnStepsChanged;
        RefreshGroups();

        controller.StateChanged += () => { Raise(nameof(StatusText)); Raise(nameof(IsRecording)); };
        controller.ContextChanged += () => Raise(nameof(ContextText));
        controller.MacroRecorded += m => { Macros.Add(m); RefreshGroups(); SelectedMacro = m; };
        controller.MacroUpdated += m =>
        {
            RefreshLibrary();
            // Show the new steps if this macro is open in the editor.
            if (ReferenceEquals(SelectedMacro, m)) { _selectedMacro = null; SelectedMacro = m; }
        };
        // Playing a macro clears its "updated" mark in the library.
        controller.ConfigChangedExternally += () => { RefreshLibrary(); Raise(nameof(SelectedMacroInfo)); };
        controller.ConfigChangedExternally += () => { Raise(nameof(ContextText)); RebindProfile(); };

        NewMacroCommand = new RelayCommand(NewMacro);
        DeleteMacroCommand = new RelayCommand(DeleteMacro);
        controller.MacroDeleted += OnMacroDeleted;
        EditMacroCommand = new RelayCommand(p => Edit(p as Macro ?? SelectedMacro));
        NewFolderCommand = new RelayCommand(NewFolder);
        FolderSettingsCommand = new RelayCommand(p => OpenFolderSettings((p as FolderRow)?.Profile ?? (p as LooseRow)?.Profile ?? SelectedProfile));
        NewMacroInFolderCommand = new RelayCommand(p =>
        {
            var folder = (p as FolderRow)?.Profile ?? (p as LooseRow)?.Profile;
            if (folder is null) return;
            SelectedProfile = folder;
            NewMacro();
        });
        DeleteFolderCommand = new RelayCommand(p => { if (p is FolderRow f) DeleteFolder(f.Profile, Application.Current.MainWindow); });
        ToggleFolderCommand = new RelayCommand(p => { if (p is FolderRow f) ToggleFolder(f.Profile); });
        DeleteSelectedCommand = new RelayCommand(DeleteSelected);
        OpenSelectedCommand = new RelayCommand(OpenSelected);
        Macros.CollectionChanged += (_, _) => RebuildLibrary();
        Profiles.CollectionChanged += (_, _) => RebuildLibrary();
        controller.EditRequested += m => Edit(m);
        DuplicateMacroCommand = new RelayCommand(DuplicateMacro, () => SelectedMacro is not null);
        TestRunCommand = new RelayCommand(() => { if (SelectedMacro is { } m) { Controller.SaveNow(); Controller.RunDelayed(m.Id, 3000); Controller.Flash("Running in 3 s · switch window"); } },
            () => SelectedMacro is not null);
        RecordCommand = new RelayCommand(ToggleRecord);
        ExportMacroCommand = new RelayCommand(ExportMacro, () => SelectedMacro is not null);
        ImportCommand = new RelayCommand(Import);
        PasteImportCommand = new RelayCommand(PasteImport);
        AddStepCommand = new RelayCommand(() => AddStep(NewStepKind), () => SelectedMacro is not null);
        AddIfHereCommand = new RelayCommand(() => AddStep(MacroStep.IfOnceKind), () => SelectedMacro is not null);
        AddIfWatchCommand = new RelayCommand(() => AddStep(MacroStep.IfWatchKind), () => SelectedMacro is not null);
        DeleteStepCommand = new RelayCommand(DeleteStep, () => SelectedStep is not null);
        DuplicateStepCommand = new RelayCommand(DuplicateStep, () => SelectedStep is not null);
        CopyStepsCommand = new RelayCommand(CopySteps, () => SelectedStep is not null);
        CopyAllStepsCommand = new RelayCommand(CopyAllSteps, () => Steps.Count > 0);
        PasteStepsCommand = new RelayCommand(PasteSteps, () => SelectedMacro is not null);
        MoveStepUpCommand = new RelayCommand(() => MoveStep(-1), () => CanMoveStep(-1));
        MoveStepDownCommand = new RelayCommand(() => MoveStep(1), () => CanMoveStep(1));
        NewProfileCommand = new RelayCommand(NewProfile);
        DeleteProfileCommand = new RelayCommand(DeleteProfile, () => SelectedProfile is { IsGlobal: false });
        ExportProfileCommand = new RelayCommand(ExportProfile, () => SelectedProfile is not null);
        UseCurrentAppCommand = new RelayCommand(UseCurrentApp, () => SelectedProfile is { IsGlobal: false });
        OpenDataFolderCommand = new RelayCommand(() => OpenFolder(Controller.Store.Directory));
        StopAllCommand = new RelayCommand(Controller.StopAll);
        PassThroughCommand = new RelayCommand(Controller.ToggleSuspended);
        PreviewPopupCommand = new RelayCommand(Controller.PreviewPopup);
        ShowMoreCommand = new RelayCommand(Controller.ShowMore);
        LoadSamplesCommand = new RelayCommand(LoadSamples);

        SelectedProfile = Profiles.FirstOrDefault(p => p.IsGlobal) ?? Profiles.FirstOrDefault();
        RebuildLibrary();
        SelectedMacro = LibraryItems.OfType<Macro>().FirstOrDefault();
    }

    // ------------------------------------------------------------------ library: folders (profiles) with their macros

    private readonly HashSet<string> _collapsed = new();
    private object? _libraryKey; // the selected Macro, or the Profile of a selected folder row

    /// <summary>Folder header rows (<see cref="FolderRow"/>) and macro rows, in display order.</summary>
    public ObservableCollection<object> LibraryItems { get; } = new();

    /// <summary>Re-filter the macros and rebuild the folder list.</summary>
    public void RefreshLibrary()
    {
        MacrosView.Refresh();
        RebuildLibrary();
    }

    /// <summary>
    /// Folders (each with its macros) in their saved order, then the macros that are in no folder (the Global
    /// profile) as loose rows under a thin divider. The divider only shows when there are folders above it.
    /// </summary>
    private void RebuildLibrary()
    {
        if (MacrosView is null) return;
        bool searching = SearchText.Trim().Length > 0 || GroupFilter != AllGroups;
        var known = Profiles.Select(p => p.Id).ToHashSet();
        bool InFolder(Macro m, Profile p) => m.ProfileId == p.Id || (p.IsGlobal && !known.Contains(m.ProfileId));
        var visible = MacrosView.Cast<Macro>().ToList();

        var items = new List<object>();
        foreach (var p in Profiles.Where(p => !p.IsGlobal))
        {
            var mine = visible.Where(m => InFolder(m, p)).ToList();
            if (searching && mine.Count == 0) continue;
            bool expanded = searching || !_collapsed.Contains(p.Id);
            items.Add(FolderRow.For(p, expanded, Config.Macros.Count(m => InFolder(m, p))));
            if (expanded) items.AddRange(Nest(mine));
        }
        var global = Config.GlobalProfile;
        var loose = visible.Where(m => InFolder(m, global)).ToList();
        if (items.Count > 0 && (!searching || loose.Count > 0))
            items.Add(new LooseRow(global, Config.Macros.Count(m => InFolder(m, global))));
        items.AddRange(Nest(loose));
        if (items.SequenceEqual(LibraryItems)) return;
        LibraryItems.Clear();
        foreach (var i in items) LibraryItems.Add(i);
        Raise(nameof(SelectedLibraryItem));
    }

    private readonly HashSet<string> _partsOpen = new();

    /// <summary>
    /// Macros that a combined macro runs (its "Run macro" steps) show folded under it, in the same folder.
    /// One level only: a macro with Run macro steps of its own is never shown as a part.
    /// </summary>
    private IEnumerable<Macro> Nest(List<Macro> mine)
    {
        var here = mine.ToDictionary(m => m.Id);
        var partOf = new Dictionary<string, Macro>();
        foreach (var m in mine)
            foreach (var r in m.Steps.OfType<RunMacroStep>())
                if (r.MacroId != m.Id && here.TryGetValue(r.MacroId, out var part)
                    && !part.Steps.OfType<RunMacroStep>().Any() && !partOf.ContainsKey(part.Id))
                    partOf[part.Id] = m;

        foreach (var m in mine)
        {
            if (partOf.ContainsKey(m.Id)) continue;
            var parts = m.Steps.OfType<RunMacroStep>().Select(r => r.MacroId).Distinct()
                .Where(id => partOf.TryGetValue(id, out var p) && p == m).Select(id => here[id]).ToList();
            bool open = _partsOpen.Contains(m.Id);
            m.ListDepth = 0;
            m.PartsArrow = parts.Count == 0 ? "" : open ? "▾" : "▸";
            yield return m;
            if (!open) continue;
            foreach (var p in parts)
            {
                p.ListDepth = 1;
                p.PartsArrow = "";
                yield return p;
            }
        }
    }

    /// <summary>Show or hide the parts under a combined macro.</summary>
    public void ToggleParts(Macro m)
    {
        if (!_partsOpen.Remove(m.Id)) _partsOpen.Add(m.Id);
        LibraryItems.Clear(); // rows redraw with the new arrow
        RebuildLibrary();
    }

    /// <summary>The selected library row: a <see cref="Macro"/> or a <see cref="FolderRow"/>.</summary>
    public object? SelectedLibraryItem
    {
        get => _libraryKey switch
        {
            Macro m when LibraryItems.Contains(m) => m,
            Profile p => LibraryItems.FirstOrDefault(x => x is FolderRow f && f.Profile == p || x is LooseRow l && l.Profile == p),
            _ => null,
        };
        set
        {
            switch (value)
            {
                case Macro m:
                    _libraryKey = m;
                    SelectedMacro = m;
                    SelectedProfile = Config.FindProfile(m.ProfileId) ?? Config.GlobalProfile;
                    break;
                case FolderRow f:
                    _libraryKey = f.Profile;
                    SelectedProfile = f.Profile;
                    break;
                case LooseRow l:
                    _libraryKey = l.Profile;
                    SelectedProfile = l.Profile;
                    break;
                default: return; // the list clears its selection while it is rebuilt; keep ours
            }
            Raise();
        }
    }

    private void ToggleFolder(Profile p)
    {
        if (!_collapsed.Remove(p.Id)) _collapsed.Add(p.Id);
        RebuildLibrary();
    }

    /// <summary>The ⚙ settings window should open for this folder; the bool says it was just created.</summary>
    public event Action<Profile, bool>? FolderSettingsRequested;

    private void OpenFolderSettings(Profile? p)
    {
        if (p is not null) FolderSettingsRequested?.Invoke(p, false);
    }

    private void NewFolder()
    {
        var p = new Profile { Name = "New folder" };
        Config.Profiles.Add(p);
        Profiles.Add(p);
        _libraryKey = p;
        SelectedProfile = p;
        Raise(nameof(SelectedLibraryItem));
        Edited();
        FolderSettingsRequested?.Invoke(p, true);
    }

    /// <summary>
    /// Delete a folder after a confirm box. Its macros are kept: they move out of the folder (to the loose
    /// "not in a folder" macros). Returns true when deleted.
    /// </summary>
    public bool DeleteFolder(Profile p, Window? owner)
    {
        if (p.IsGlobal) return false;
        int count = Config.MacrosFor(p).Count();
        if (!Overlay.ConfirmWindow.Ask($"Delete folder \"{p.Name}\"?",
                count == 0 ? "The folder is empty."
                    : $"Only the folder goes. Its {count} macro{(count == 1 ? " stays" : "s stay")}, outside any folder.",
                "Delete folder", owner)) return false;
        foreach (var m in Config.MacrosFor(p).ToList()) m.ProfileId = Profile.GlobalId;
        Config.Profiles.Remove(p);
        Profiles.Remove(p);
        _collapsed.Remove(p.Id);
        SelectedProfile = Profiles.FirstOrDefault(x => x.IsGlobal);
        if (ReferenceEquals(_libraryKey, p)) _libraryKey = SelectedProfile;
        RefreshLibrary();
        Raise(nameof(SelectedLibraryItem));
        Edited();
        Controller.Flash($"✕ Deleted folder {p.Name}", danger: true);
        return true;
    }

    public void ExportFolder(Profile p)
    {
        var dlg = new SaveFileDialog { Filter = FileFilter, FileName = SafeFileName(p.Name) + ConfigStore.FileExtension };
        if (dlg.ShowDialog() != true) return;
        TryIo(() => ConfigStore.Export(dlg.FileName, Config.MacrosFor(p), p), "Exported " + Path.GetFileName(dlg.FileName));
    }

    /// <summary>Del in the library: delete the selected macro, or the selected folder. Both ask first.</summary>
    private void DeleteSelected()
    {
        if (_libraryKey is Profile p) DeleteFolder(p, Application.Current.MainWindow);
        else if (SelectedMacro is { } m) Controller.DeleteMacro(m, Application.Current.MainWindow);
    }

    /// <summary>Enter in the library: edit the selected macro, or open the selected folder's settings.</summary>
    private void OpenSelected()
    {
        if (_libraryKey is Profile p) OpenFolderSettings(p);
        else Edit(SelectedMacro);
    }

    public ICommand NewFolderCommand { get; }
    public ICommand FolderSettingsCommand { get; }
    public ICommand NewMacroInFolderCommand { get; }
    public ICommand DeleteFolderCommand { get; }
    public ICommand ToggleFolderCommand { get; }
    public ICommand DeleteSelectedCommand { get; }
    public ICommand OpenSelectedCommand { get; }

    public AppController Controller { get; }
    public AppConfig Config => Controller.Config;
    public AppSettings Settings => Config.Settings;

    // ------------------------------------------------------------------ option lists

    /// <summary>The add bar's kinds; IF boxes have their own row.</summary>
    public IReadOnlyList<string> StepKinds { get; } =
        MacroStep.AllKinds.Where(k => k is not (MacroStep.IfOnceKind or MacroStep.IfWatchKind)).ToList();
    public Array KeyActions { get; } = Enum.GetValues(typeof(KeyAction));
    public Array MouseButtons { get; } = Enum.GetValues(typeof(Core.Models.MouseButton));
    public Array ButtonActions { get; } = Enum.GetValues(typeof(ButtonAction));
    public Array CoordinateModes { get; } = Enum.GetValues(typeof(CoordinateMode));
    public Array TriggerModes { get; } = Enum.GetValues(typeof(TriggerMode));
    public IReadOnlyList<string> Themes { get; } = new[] { "dark", "light" };
    public IReadOnlyList<string> PopupPositions { get; } = new[] { "cursor", "center" };
    public IReadOnlyList<int> ItemCounts { get; } = new[] { 5, 6, 7, 8 };
    public IReadOnlyList<string> KeyNameList { get; } = KeyNames.AllNames.OrderBy(n => n.Length > 1).ThenBy(n => n).ToList();

    // ------------------------------------------------------------------ macros

    public ObservableCollection<Macro> Macros { get; }
    public ICollectionView MacrosView { get; }
    public ObservableCollection<string> Groups { get; } = new();
    public ObservableCollection<MacroStep> Steps { get; } = new();

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) RefreshLibrary(); }
    }

    public string GroupFilter
    {
        get => _groupFilter;
        set { if (Set(ref _groupFilter, value ?? AllGroups)) RefreshLibrary(); }
    }

    public Macro? SelectedMacro
    {
        get => _selectedMacro;
        set
        {
            // The library list pushes null when a search hides the selected macro; keep it (the editor may show it).
            if (value is null && _selectedMacro is not null && Config.Macros.Contains(_selectedMacro)) return;
            ApplySelection(value);
        }
    }

    /// <summary>Select a macro, clearing the search and group filter if they hide it.</summary>
    public void Select(Macro? macro)
    {
        if (macro is not null && !MacrosView.Cast<Macro>().Contains(macro))
        {
            _searchText = "";
            _groupFilter = AllGroups;
            Raise(nameof(SearchText));
            Raise(nameof(GroupFilter));
            RefreshLibrary();
        }
        ApplySelection(macro);
    }

    /// <summary>Open the editor window on a macro (the ✎ buttons, double-click, Enter, the pop-up).</summary>
    public void Edit(Macro? macro, bool focusName = false)
    {
        if (macro is null || Config.FindMacro(macro.Id) is null) return;
        EditRequested?.Invoke(macro, focusName);
    }

    /// <summary>The editor window should open on this macro; the bool asks it to focus the name box.</summary>
    public event Action<Macro, bool>? EditRequested;

    /// <summary>The selected macro was deleted (raised before a neighbour is selected); the editor closes.</summary>
    public event Action? SelectedMacroDeleted;

    private void ApplySelection(Macro? value)
    {
        {
            if (!Set(ref _selectedMacro, value, nameof(SelectedMacro))) return;
            if (value is not null) _libraryKey = value;
            Raise(nameof(SelectedLibraryItem));
            _syncingSteps = true;
            Steps.Clear();
            if (value is not null) foreach (var s in value.Steps) Steps.Add(s);
            _syncingSteps = false;
            StepBlocks.Layout(Steps);
            SelectedStep = Steps.FirstOrDefault();
            Raise(nameof(HasSelectedMacro));
            Raise(nameof(NoSelectedMacro));
            Raise(nameof(MacroModeOptions));
            Raise(nameof(SelectedMacroInfo));
            LoadRules();
        }
    }

    // ------------------------------------------------------------------ run macro / rules

    /// <summary>A macro in a drop-down; a null id is "none".</summary>
    public sealed record MacroChoice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>
    /// Every macro, for "Run macro" steps. The macro being edited is
    /// included on purpose: a list without it goes stale when another macro is picked, and the drop-downs
    /// would then lose their value. Running itself is refused when the macro starts.
    /// </summary>
    public IReadOnlyList<MacroChoice> OtherMacros => Config.Macros
        .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
        .Select(m => new MacroChoice(m.Id, m.Name)).ToList();

    /// <summary>Finds a macro id by name (for "run"/"start" lines in rule scripts).</summary>
    /// <summary>The selected macro has an IF (box or variable) with this name, for "stop if" / "start if".</summary>
    public bool HasIfNamed(string name) =>
        SelectedMacro?.AllRules().Any(r => r.Name.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) == true;

    public string? FindMacroIdByName(string name) =>
        Config.Macros.FirstOrDefault(m => m.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))?.Id;

    /// <summary>The selected macro's old variables (moved into the step list on load, so normally none).</summary>
    public ObservableCollection<RuleViewModel> Rules { get; } = new();

    /// <summary>Every IF of the selected macro (old variables and the IF boxes in the steps), for "Repeat until" lists.</summary>
    public IEnumerable<RuleViewModel> AllRuleVms => Rules.Concat(Steps.OfType<IfStep>().Select(IfVm));

    private void RulesChanged()
    {
        foreach (var r in AllRuleVms) r.RefreshUntil();
    }

    /// <summary>A rule was renamed: the other rules' "until" lists show its name.</summary>
    internal void RefreshRuleNames(RuleViewModel renamed)
    {
        foreach (var r in AllRuleVms) if (r != renamed || r.Stages.Count > 0) r.RefreshUntil();
    }

    private void LoadRules()
    {
        Rules.Clear();
        if (SelectedMacro is { } m)
        {
            // Ids must be unique inside a macro, so "until" points at one rule (older files have none).
            var seen = new HashSet<string>();
            foreach (var r in m.AllRules())
                if (string.IsNullOrEmpty(r.Id) || !seen.Add(r.Id)) { r.Id = MacroRule.NewId(); seen.Add(r.Id); }
            foreach (var r in m.Rules) Rules.Add(new RuleViewModel(this, r));
        }
        RulesChanged();
        Raise(nameof(OtherMacros));
    }

    public bool HasSelectedMacro => SelectedMacro is not null;
    public bool NoSelectedMacro => SelectedMacro is null;

    public MacroStep? SelectedStep
    {
        get => _selectedStep;
        set
        {
            if (!Set(ref _selectedStep, value)) return;
            SelectedIfVm = value is IfStep f ? IfVm(f) : null;
            Raise(nameof(SelectedIfVm));
        }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<IfStep, RuleViewModel> _ifVms = new();

    /// <summary>The editor model of an IF block's box in the step list (one per IF, kept while the IF exists).</summary>
    public RuleViewModel IfVm(IfStep f) => _ifVms.GetValue(f, s => new RuleViewModel(this, s.Rule, null, s));

    /// <summary>The view model the app runs on (for converters in the step rows).</summary>
    public static MainViewModel? Current { get; private set; }

    /// <summary>The selected step when it is an IF block: its checks and how it checks.</summary>
    public RuleViewModel? SelectedIfVm { get; private set; }

    private bool _layoutQueued;
    private bool _untilQueued;

    /// <summary>
    /// Work out the IF blocks again (indents, folded rows) and redraw the step rows, once things settle.
    /// <paramref name="refreshUntil"/> false skips rebuilding every IF's "Repeat until" list: folding a box
    /// does not change which IFs there are, and rebuilding those lists made folding slow.
    /// </summary>
    public void RelayoutSteps(bool refreshUntil = true)
    {
        _untilQueued |= refreshUntil;
        if (_layoutQueued) return;
        _layoutQueued = true;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _layoutQueued = false;
            StepBlocks.Layout(Steps);
            if (SelectedStep is { Hidden: true } hidden) SelectedStep = OpenBlockOf(hidden);
            if (_untilQueued) foreach (var r in AllRuleVms) r.RefreshUntil();
            _untilQueued = false;
            StepsDisplayChanged?.Invoke();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>The outermost folded IF that hides <paramref name="step"/> (or the step itself).</summary>
    private MacroStep OpenBlockOf(MacroStep step)
    {
        var ends = StepBlocks.Ends(Steps);
        int i = Steps.IndexOf(step);
        for (int j = 0; j < i; j++)
            if (Steps[j] is IfStep { Rule.Collapsed: true } f && ends[j] >= i) return f;
        return step;
    }

    /// <summary>Fold or unfold an IF block in the step list.</summary>
    public void ToggleFold(IfStep f)
    {
        f.Rule.Collapsed = !f.Rule.Collapsed;
        Controller.MarkDirty(); // only saved; no hotkey or trigger settings change
        RelayoutSteps(refreshUntil: false);
    }

    public string NewStepKind
    {
        get => _newStepKind;
        set => Set(ref _newStepKind, value);
    }

    /// <summary>"" (= all modes) plus the modes of the selected macro's profile.</summary>
    public IReadOnlyList<string> MacroModeOptions =>
        new[] { "" }.Concat(Config.FindProfile(SelectedMacro?.ProfileId)?.Modes ?? new List<string>()).ToList();

    public string SelectedMacroInfo => SelectedMacro is { } m
        ? $"{m.Steps.Count} STEP{(m.Steps.Count == 1 ? "" : "S")} · ~{m.EstimatedDurationMs()} MS · USED {m.UsageCount}×"
          + (m.UpdatedUtc is { } u ? $" · NEW REC {u.ToLocalTime():d MMM}".ToUpperInvariant() : "")
        : "";

    private bool FilterMacro(object o)
    {
        if (o is not Macro m) return false;
        if (GroupFilter != AllGroups && !string.Equals(m.Group, GroupFilter, StringComparison.OrdinalIgnoreCase)) return false;
        var q = SearchText.Trim();
        if (q.Length == 0) return true;
        var profile = Config.FindProfile(m.ProfileId)?.Name ?? "";
        return $"{m.Name} {m.Group} {string.Join(' ', m.Tags)} {profile} {m.Hotkey}".Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_syncingSteps || SelectedMacro is null) return;
        SelectedMacro.Steps = Steps.ToList();
        Edited();
        RelayoutSteps();
    }

    private void NewMacro()
    {
        var m = new Macro
        {
            Name = "New macro",
            ProfileId = SelectedProfile?.Id ?? Profile.GlobalId,
            Order = NextOrder(),
            Steps = { new KeyStep { Key = "A" } },
        };
        Config.Macros.Add(m);
        Macros.Add(m);
        SearchText = "";
        SelectedMacro = m;
        Edited();
        Edit(m, focusName: true);
    }

    /// <summary>Delete the given macro (row ✕ button) or the selected one; the controller asks first.</summary>
    private void DeleteMacro(object? parameter)
    {
        if ((parameter as Macro ?? SelectedMacro) is not { } m) return;
        Controller.DeleteMacro(m, Application.Current.MainWindow);
    }

    /// <summary>A macro was deleted (here or from the pop-up): drop it from the lists.</summary>
    private void OnMacroDeleted(Macro m)
    {
        int index = MacrosView.Cast<Macro>().ToList().IndexOf(m);
        bool wasSelected = ReferenceEquals(SelectedMacro, m);
        if (wasSelected) SelectedMacroDeleted?.Invoke();
        Macros.Remove(m);
        if (wasSelected)
        {
            var rest = MacrosView.Cast<Macro>().ToList();
            ApplySelection(rest.Count == 0 ? null : rest[Math.Clamp(index, 0, rest.Count - 1)]);
        }
        RefreshGroups();
        Edited();
    }

    private void DuplicateMacro()
    {
        if (SelectedMacro is not { } m) return;
        var copy = m.Clone(newId: true);
        copy.Name = m.Name + " copy";
        copy.Order = m.Order;
        // Insert right after the original.
        foreach (var x in Config.Macros.Where(x => x.Order > m.Order)) x.Order++;
        copy.Order = m.Order + 1;
        Config.Macros.Add(copy);
        Macros.Add(copy);
        RefreshLibrary();
        SelectedMacro = copy;
        Edited();
    }

    /// <summary>
    /// Drag and drop in the library: onto a macro puts <paramref name="source"/> there (moving it into that macro's
    /// folder if needed); onto a folder row moves it to the end of that folder.
    /// </summary>
    public void MoveMacro(Macro source, object target)
    {
        if (ReferenceEquals(source, target)) return;
        var targetFolder = target switch
        {
            FolderRow f => f.Profile,
            LooseRow l => l.Profile,
            Macro t => Config.FindProfile(t.ProfileId) ?? Config.GlobalProfile,
            _ => null,
        };
        if (targetFolder is null) return;
        bool moved = (Config.FindProfile(source.ProfileId) ?? Config.GlobalProfile) != targetFolder;
        source.ProfileId = targetFolder.Id;
        if (moved)
        {
            _collapsed.Remove(targetFolder.Id);
            Controller.Flash(targetFolder.IsGlobal ? $"Moved {source.Name} out of its folder" : $"Moved {source.Name} to {targetFolder.Name}");
        }

        var ordered = Config.Macros.OrderBy(m => m.Order).ToList();
        ordered.Remove(source);
        if (target is Macro tm) ordered.Insert(ordered.IndexOf(tm) + (source.Order < tm.Order ? 1 : 0), source);
        else ordered.Add(source);
        for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i;
        RefreshLibrary();
        SelectedMacro = source;
        Edited();
    }

    private int NextOrder() => Config.Macros.Count == 0 ? 0 : Config.Macros.Max(m => m.Order) + 1;

    private void ToggleRecord()
    {
        if (Controller.IsRecording) { Controller.StopRecording(); return; }
        Controller.StartRecording(SelectedProfile?.Id);
        // Get out of the way so the recording captures the target app, not this window.
        Application.Current.MainWindow!.WindowState = WindowState.Minimized;
    }

    public bool IsRecording => Controller.IsRecording;

    // ------------------------------------------------------------------ steps

    private void AddStep(string kind)
    {
        if (SelectedMacro is null) return;
        var step = MacroStep.Create(kind);
        if (step is MouseMoveStep or WaitForPixelStep)
        {
            // Pre-fill with the current cursor position; handy for coordinates.
            var cur = System.Windows.Forms.Cursor.Position;
            var p = ScreenScaleOf(SelectedMacro).Invert(cur.X, cur.Y);
            if (step is MouseMoveStep mv) { mv.X = p.X; mv.Y = p.Y; }
            if (step is WaitForPixelStep wp) { wp.X = p.X; wp.Y = p.Y; }
        }
        int at = InsertIndex();
        if (step is IfStep f)
        {
            // A new IF block watches the spot under the cursor (with its color now); the steps go between IF and END IF.
            var cur = System.Windows.Forms.Cursor.Position;
            var p = ScreenScaleOf(SelectedMacro).Invert(cur.X, cur.Y);
            f.Rule.X = p.X; f.Rule.Y = p.Y;
            f.Rule.Color = $"#{new Input.InputSender().GetPixel(cur.X, cur.Y):X6}";
            Steps.Insert(at, step);
            Steps.Insert(at + 1, new EndIfStep());
            SelectedStep = step;
            Controller.Flash("New IF · pick its spot with ◎ or an area with ▭ · steps added now go inside it");
            return;
        }
        Steps.Insert(at, step);
        SelectedStep = step;
    }

    /// <summary>
    /// Where new steps go: after the selected step, so inside an open IF block when its IF is selected; after a
    /// folded block when its IF is selected; at the end when nothing is selected.
    /// </summary>
    private int InsertIndex()
    {
        if (SelectedStep is not { } s) return Steps.Count;
        int i = Steps.IndexOf(s);
        if (i < 0) return Steps.Count;
        return s is IfStep { Rule.Collapsed: true } ? StepBlocks.BlockEnd(Steps, i) : i + 1;
    }

    /// <summary>
    /// Bound to a hotkey capture box: pressing e.g. Ctrl+Shift+S there inserts the matching steps
    /// (Ctrl down, Shift down, S press, Shift up, Ctrl up) after the selected step. Always reads back empty.
    /// </summary>
    public string ShortcutToAdd
    {
        get => "";
        set
        {
            if (SelectedMacro is null || string.IsNullOrEmpty(value) || !Hotkey.TryParse(value, out var hk)) return;
            var mods = new List<string>();
            if (hk.Ctrl) mods.Add("Ctrl");
            if (hk.Alt) mods.Add("Alt");
            if (hk.Shift) mods.Add("Shift");
            if (hk.Win) mods.Add("Win");

            var added = new List<MacroStep>();
            foreach (var m in mods) added.Add(new KeyStep { Key = m, Action = KeyAction.Down });
            if (Core.Playback.PlaybackEngine.VkToButton(hk.Vk) is { } button)
                added.Add(new MouseClickStep { Button = button });
            else
                added.Add(new KeyStep { Key = KeyNames.GetName(hk.Vk) });
            for (int i = mods.Count - 1; i >= 0; i--) added.Add(new KeyStep { Key = mods[i], Action = KeyAction.Up });

            int at = InsertIndex();
            foreach (var s in added) Steps.Insert(at++, s);
            SelectedStep = added[^1];
            Controller.Flash($"Added {value}");
            // Clear the capture box once the binding update has finished.
            Application.Current.Dispatcher.BeginInvoke(() => Raise(nameof(ShortcutToAdd)));
        }
    }

    /// <summary>Puts recorded steps after the selected step (or at the end) and selects the last one.</summary>
    /// <summary>Stretch from a macro's own coordinates to this screen (picked spots go the other way).</summary>
    public static ScreenScale ScreenScaleOf(Macro? m) =>
        m is null ? ScreenScale.None : ScreenScale.For(m, Input.InputSender.PrimaryScreenSize());

    public int InsertSteps(IReadOnlyList<MacroStep> steps)
    {
        if (SelectedMacro is null || steps.Count == 0) return 0;
        // Recorded in this screen's pixels; the macro may have been made on another size.
        ScreenScaleOf(SelectedMacro).InvertSteps(steps);
        int at = InsertIndex();
        foreach (var s in steps) Steps.Insert(at++, s);
        SelectedStep = steps[^1];
        return steps.Count;
    }

    private void DeleteStep()
    {
        if (SelectedStep is not { } s) return;
        int i = Steps.IndexOf(s);
        // Deleting an IF or its END IF removes both; the steps inside stay.
        var ends = StepBlocks.Ends(Steps);
        if (s is IfStep)
        {
            if (ends[i] < Steps.Count && Steps[ends[i]] is EndIfStep) Steps.RemoveAt(ends[i]);
        }
        else if (s is EndIfStep && Array.IndexOf(ends, i) is var open and >= 0)
        {
            Steps.RemoveAt(i);
            i = open;
            s = Steps[open];
        }
        Steps.Remove(s);
        SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(i, Steps.Count - 1)];
    }

    private void DuplicateStep()
    {
        if (SelectedStep is not { } s) return;
        int i = Steps.IndexOf(s);
        // An IF copies its whole block.
        int end = s is IfStep ? StepBlocks.BlockEnd(Steps, i) : i + 1;
        var copies = Steps.Skip(i).Take(end - i).Select(x => x.Clone()).ToList();
        int at = end;
        foreach (var c in copies) Steps.Insert(at++, c);
        SelectedStep = copies[0];
    }

    private bool CanMoveStep(int delta) =>
        SelectedStep is { } s && StepBlocks.MoveTarget(Steps, Steps.IndexOf(s), delta, out _) >= 0;

    /// <summary>
    /// ▲ / ▼: an IF moves with its whole block. A step goes into or out of an open IF box one row at a time, and
    /// jumps over a folded box in one go (it used to disappear inside it).
    /// </summary>
    private void MoveStep(int delta)
    {
        if (SelectedStep is not { } s) return;
        int i = Steps.IndexOf(s);
        int to = StepBlocks.MoveTarget(Steps, i, delta, out int count);
        if (to < 0) return;
        // ObservableCollection.Move keeps the rows (and the selection) instead of removing and adding them.
        if (to < i) for (int k = 0; k < count; k++) Steps.Move(i + k, to + k);
        else for (int k = 0; k < count; k++) Steps.Move(i, to + count - 1);
        SelectedStep = s;
    }

    // ------------------------------------------------------------------ copy / paste steps

    /// <summary>The selected step (an IF with its whole box) for the clipboard.</summary>
    private List<MacroStep> SelectedBlock()
    {
        if (SelectedStep is not { } s) return new();
        int i = Steps.IndexOf(s);
        if (i < 0) return new();
        int end = s is IfStep ? StepBlocks.BlockEnd(Steps, i) : i + 1;
        return Steps.Skip(i).Take(end - i).ToList();
    }

    private void CopySteps() => CopyToClipboard(SelectedBlock());

    private void CopyAllSteps() => CopyToClipboard(Steps.ToList());

    private void CopyToClipboard(List<MacroStep> steps)
    {
        if (SelectedMacro is not { } m || steps.Count == 0) return;
        m.EnsureScreenSize(Input.InputSender.PrimaryScreenSize());
        var text = StepClipboard.Copy(m, steps);
        TryIo(() => Clipboard.SetText(text),
            $"Copied {steps.Count} step{(steps.Count == 1 ? "" : "s")} · open another macro and paste (Ctrl+V)");
    }

    /// <summary>Paste copied steps (or every step of a macro copied with "Copy as text") after the selected step.</summary>
    private void PasteSteps()
    {
        if (SelectedMacro is not { } m) return;
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception) { text = ""; }
        if (StepClipboard.Parse(text) is not { } pasted)
        {
            Controller.Flash("Nothing to paste · copy steps or a macro first", danger: true);
            return;
        }
        int at = InsertIndex();
        foreach (var s in pasted.Steps) Steps.Insert(at++, s);
        SelectedStep = pasted.Steps[0];
        string n = $"{pasted.Steps.Count} step{(pasted.Steps.Count == 1 ? "" : "s")}";
        if (pasted.OtherScreenThan(m))
            Controller.Flash($"Pasted {n} · made on {pasted.ScreenWidth}×{pasted.ScreenHeight}, this macro is {m.ScreenWidth}×{m.ScreenHeight}: check the spots", danger: true);
        else
            Controller.Flash($"Pasted {n}");
    }

    // ------------------------------------------------------------------ profiles

    public ObservableCollection<Profile> Profiles { get; }

    public Profile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value)) return;
            Raise(nameof(SelectedProfileInfo));
            Raise(nameof(ProfileModes));
        }
    }

    public IReadOnlyList<string> ProfileModes => SelectedProfile?.Modes.ToList() ?? new List<string>();

    public string SelectedProfileInfo => SelectedProfile is { } p
        ? $"{Config.MacrosFor(p).Count()} MACROS" + (p.IsGlobal ? " · FALLBACK FOR EVERY APP WITHOUT A PROFILE" : "")
        : "";

    private void NewProfile()
    {
        var p = new Profile { Name = "New profile" };
        if (Controller.LastExternalProcess.Length > 0)
        {
            p.Name = Controller.LastExternalProcess;
            p.Processes.Add(Controller.LastExternalProcess);
        }
        Config.Profiles.Add(p);
        Profiles.Add(p);
        SelectedProfile = p;
        Edited();
    }

    private void DeleteProfile()
    {
        if (SelectedProfile is not { IsGlobal: false } p) return;
        int count = Config.MacrosFor(p).Count();
        if (!Overlay.ConfirmWindow.Ask($"Delete profile \"{p.Name}\"?",
                $"Its {count} macro{(count == 1 ? "" : "s")} move to the Global profile; no macros are deleted.",
                "Delete profile", Application.Current.MainWindow)) return;
        foreach (var m in Config.MacrosFor(p).ToList()) m.ProfileId = Profile.GlobalId;
        Config.Profiles.Remove(p);
        Profiles.Remove(p);
        SelectedProfile = Profiles.FirstOrDefault();
        Edited();
    }

    private void UseCurrentApp()
    {
        if (SelectedProfile is not { } p || Controller.LastExternalProcess.Length == 0) return;
        if (!p.Processes.Contains(Controller.LastExternalProcess, StringComparer.OrdinalIgnoreCase))
            p.Processes.Add(Controller.LastExternalProcess);
        RebindProfile();
        Edited();
    }

    // ------------------------------------------------------------------ import / export

    private void ExportMacro()
    {
        if (SelectedMacro is not { } m) return;
        var dlg = new SaveFileDialog { Filter = FileFilter, FileName = SafeFileName(m.Name) + ConfigStore.FileExtension };
        if (dlg.ShowDialog() != true) return;
        TryIo(() => ConfigStore.Export(dlg.FileName, new[] { m }), "Exported " + Path.GetFileName(dlg.FileName));
    }

    private void ExportProfile()
    {
        if (SelectedProfile is not { } p) return;
        var dlg = new SaveFileDialog { Filter = FileFilter, FileName = SafeFileName(p.Name) + ConfigStore.FileExtension };
        if (dlg.ShowDialog() != true) return;
        TryIo(() => ConfigStore.Export(dlg.FileName, Config.MacrosFor(p), p), "Exported " + Path.GetFileName(dlg.FileName));
    }

    // ------------------------------------------------------------------ sharing (offline: a file or text you send yourself)

    /// <summary>What a library row shares: one macro, or a folder with all of its macros.</summary>
    private (string Name, string Text)? ShareContent(object? row) => row switch
    {
        Macro m => (m.Name, ConfigStore.ExportText(new[] { m })),
        FolderRow f => (f.Profile.Name, ConfigStore.ExportText(Config.MacrosFor(f.Profile), f.Profile)),
        _ => null,
    };

    /// <summary>Save a library row as a .macropop.json file to send to someone.</summary>
    public void ShareToFile(object? row)
    {
        if (ShareContent(row) is not { } c) return;
        var dlg = new SaveFileDialog { Filter = FileFilter, FileName = SafeFileName(c.Name) + ConfigStore.FileExtension };
        if (dlg.ShowDialog() != true) return;
        TryIo(() => File.WriteAllText(dlg.FileName, c.Text), "Saved " + Path.GetFileName(dlg.FileName) + " · send it, they press IMPORT");
    }

    /// <summary>Copy a library row as text; the receiver copies it and presses PASTE.</summary>
    public void ShareAsText(object? row)
    {
        if (ShareContent(row) is not { } c) return;
        TryIo(() => Clipboard.SetText(c.Text), "Copied " + c.Name + " · they copy it and press PASTE");
    }

    /// <summary>PASTE in the library: add macros or a folder from text on the clipboard.</summary>
    private void PasteImport()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception) { text = ""; }
        if (string.IsNullOrWhiteSpace(text)) { Controller.Flash("Nothing to paste · copy a shared macro first", danger: true); return; }
        ImportBundle(() => ConfigStore.ParseBundle(text), "Pasted");
    }

    private void Import()
    {
        var dlg = new OpenFileDialog { Filter = FileFilter };
        var samples = Path.Combine(AppContext.BaseDirectory, "samples");
        if (Directory.Exists(samples)) dlg.InitialDirectory = samples;
        if (dlg.ShowDialog() != true) return;
        ImportFile(dlg.FileName);
    }

    public void ImportFile(string path) => ImportBundle(() => ConfigStore.ReadBundle(path), $"Imported {Path.GetFileName(path)}");

    /// <summary>Add a shared bundle: a folder comes in as a new folder with all its macros.</summary>
    private void ImportBundle(Func<ExportBundle> read, string success)
    {
        TryIo(() =>
        {
            var bundle = read();
            var imported = ConfigStore.Import(Config, bundle, SelectedProfile?.Id ?? Profile.GlobalId);
            ReloadCollections();
            SelectedMacro = imported.FirstOrDefault() ?? SelectedMacro;
            Edited();
        }, success);
    }

    private void LoadSamples()
    {
        foreach (var m in Core.Samples.SampleData.CreateSampleMacros()) { m.Order = NextOrder(); Config.Macros.Add(m); }
        ReloadCollections();
        Edited();
    }

    private void TryIo(Action action, string success)
    {
        try { action(); Controller.Flash(success); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Macro", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    // ------------------------------------------------------------------ general settings with side effects

    /// <summary>The "How to use" tips on the Pop-up page ("Got it" hides them, General can show them again).</summary>
    public bool ShowHowTo
    {
        get => !Settings.General.HideHowTo;
        set { Settings.General.HideHowTo = !value; Raise(); Edited(); }
    }

    public ICommand HideHowToCommand => new RelayCommand(() => ShowHowTo = false);

    public bool StartWithWindows
    {
        get => Settings.General.StartWithWindows;
        set
        {
            Settings.General.StartWithWindows = value;
            StartupRegistration.Apply(value);
            Raise();
            Edited();
        }
    }

    public IReadOnlyList<string> TextSizeOptions => Core.Layout.TextFit.Options;

    /// <summary>A main-window section (by its title) is folded shut. Saved.</summary>
    public bool IsFolded(string section) => Settings.General.FoldedSections.Contains(section);

    public void SetFolded(string section, bool folded)
    {
        var list = Settings.General.FoldedSections;
        list.Remove(section);
        if (folded) list.Add(section);
        Edited();
    }

    /// <summary>"auto" or a percentage; the main window re-fits when this changes.</summary>
    public string TextSize
    {
        get => Settings.General.TextSize;
        set
        {
            Settings.General.TextSize = string.IsNullOrWhiteSpace(value) ? "auto" : value;
            Raise();
            Edited();
        }
    }

    public string Theme
    {
        get => Settings.General.Theme;
        set
        {
            Settings.General.Theme = value;
            ApplyColors();
            Raise();
            Edited();
            foreach (var c in ColorSlots) c.Refresh();
        }
    }

    // ------------------------------------------------------------------ custom colors

    private List<ColorSlotViewModel>? _colorSlots;

    /// <summary>Every changeable color (General page → COLORS).</summary>
    public IReadOnlyList<ColorSlotViewModel> ColorSlots =>
        _colorSlots ??= ThemeColors.Slots.Select(s => new ColorSlotViewModel(s, this)).ToList();

    /// <summary>Theme + custom colors → all windows.</summary>
    public void ApplyColors() => ThemeManager.Apply(Settings.General);

    // ------------------------------------------------------------------ background picture

    /// <summary>File name of the background picture, or "" for the grid.</summary>
    public string BackgroundImage => Settings.General.BackgroundImage;
    public bool HasBackgroundImage => BackgroundImage.Length > 0;
    public string BackgroundText => HasBackgroundImage ? BackgroundImage : "NONE · GRID LINES";

    /// <summary>How much of the background color covers the picture (0–90 %), so text stays readable.</summary>
    public double BackgroundDim
    {
        get => Settings.General.BackgroundDim;
        set
        {
            Settings.General.BackgroundDim = Math.Clamp(value, 0, 0.9);
            Raise();
            if (HasBackgroundImage) ApplyColors();
            Edited();
        }
    }

    /// <summary>Picture size, 1 (just fills the window) to 4.</summary>
    public double BackgroundZoom
    {
        get => Settings.General.BackgroundZoom;
        set { Settings.General.BackgroundZoom = Math.Clamp(value, 1, 4); BackgroundChanged(); }
    }

    /// <summary>Picture position left ↔ right, 0–1.</summary>
    public double BackgroundX
    {
        get => Settings.General.BackgroundX;
        set { Settings.General.BackgroundX = Math.Clamp(value, 0, 1); BackgroundChanged(); }
    }

    /// <summary>Picture position top ↔ bottom, 0–1.</summary>
    public double BackgroundY
    {
        get => Settings.General.BackgroundY;
        set { Settings.General.BackgroundY = Math.Clamp(value, 0, 1); BackgroundChanged(); }
    }

    private void BackgroundChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        Raise(name);
        if (HasBackgroundImage) ApplyColors();
        Edited();
    }

    /// <summary>RESET SIZE + POSITION: fill the window, centered.</summary>
    public ICommand ResetBackgroundFitCommand => _resetFit ??= new RelayCommand(() =>
    {
        Settings.General.BackgroundZoom = 1;
        Settings.General.BackgroundX = Settings.General.BackgroundY = 0.5;
        Raise(nameof(BackgroundZoom)); Raise(nameof(BackgroundX)); Raise(nameof(BackgroundY));
        if (HasBackgroundImage) ApplyColors();
        Edited();
    });
    private ICommand? _resetFit;

    /// <summary>CHOOSE PICTURE: copy the file into the backgrounds folder (so the config stays portable) and use it.</summary>
    private void ChooseBackground()
    {
        var dir = Controller.Store.BackgroundDirectory;
        var dlg = new OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp", Title = "Choose a background picture" };
        if (dlg.ShowDialog() != true) return;
        TryIo(() =>
        {
            System.IO.Directory.CreateDirectory(dir);
            var name = Path.GetFileName(dlg.FileName);
            var dest = Path.Combine(dir, name);
            if (!string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(dlg.FileName, dest, overwrite: true);
            SetBackground(name);
        }, "Background picture set");
    }

    private void SetBackground(string name)
    {
        Settings.General.BackgroundImage = name;
        ApplyColors();
        Raise(nameof(BackgroundImage));
        Raise(nameof(HasBackgroundImage));
        Raise(nameof(BackgroundText));
        Edited();
    }

    public ICommand ChooseBackgroundCommand => _chooseBackground ??= new RelayCommand(ChooseBackground);
    private ICommand? _chooseBackground;
    public ICommand RemoveBackgroundCommand => _removeBackground ??= new RelayCommand(() => SetBackground(""));
    private ICommand? _removeBackground;

    /// <summary>RESET ALL COLORS: back to the theme's own colors.</summary>
    private void ResetColors()
    {
        if (Settings.General.Colors.Count == 0) return;
        Settings.General.Colors.Clear();
        ApplyColors();
        Edited();
        foreach (var c in ColorSlots) c.Refresh();
        Controller.Flash("Colors reset to the theme");
    }

    public ICommand ResetColorsCommand => _resetColors ??= new RelayCommand(ResetColors);
    private ICommand? _resetColors;

    public ICommand ResetColorCommand => _resetColor ??= new RelayCommand(p => (p as ColorSlotViewModel)?.Set(null));
    private ICommand? _resetColor;


    /// <summary>Readable name for a hotkey string, e.g. XButton1 → MOUSE BUTTON 4 (BACK).</summary>
    public static string Friendly(string? hotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey)) return "(NOT SET)";
        return hotkey.Replace("XButton1", "Mouse button 4 (back)").Replace("XButton2", "Mouse button 5 (forward)")
            .Replace("MButton", "Middle mouse button").Replace("LButton", "Left click").Replace("RButton", "Right click")
            .ToUpperInvariant();
    }

    // ------------------------------------------------------------------ status

    public string ContextText
    {
        get
        {
            var ctx = Controller.CurrentContext;
            var p = Controller.CurrentProfile;
            var app = ctx.ProcessName.Length == 0 ? "—" : ctx.ProcessName;
            var folder = p.IsGlobal ? "none (outside folders)" : p.Name;
            return $"APP      {app}\nFOLDER   {folder}{(p.ActiveMode is { Length: > 0 } m ? " · " + m : "")}{(p.PopupEnabled ? "" : " (pop-up off)")}";
        }
    }

    public string StatusText
    {
        get
        {
            if (Controller.IsSuspended) return "HOOKS PAUSED";
            if (Controller.IsRecording) return "● RECORDING";
            int n = Controller.Engine.RunningIds.Count;
            return n == 0 ? "READY" : $"RUNNING {n}";
        }
    }

    // ------------------------------------------------------------------ commands

    public ICommand NewMacroCommand { get; }
    public ICommand DeleteMacroCommand { get; }
    public ICommand EditMacroCommand { get; }
    public ICommand DuplicateMacroCommand { get; }
    public ICommand TestRunCommand { get; }
    public ICommand RecordCommand { get; }
    public ICommand ExportMacroCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand PasteImportCommand { get; }
    public ICommand AddStepCommand { get; }
    public ICommand AddIfHereCommand { get; }
    public ICommand AddIfWatchCommand { get; }
    public ICommand DeleteStepCommand { get; }
    public ICommand DuplicateStepCommand { get; }
    public ICommand CopyStepsCommand { get; }
    public ICommand CopyAllStepsCommand { get; }
    public ICommand PasteStepsCommand { get; }
    public ICommand MoveStepUpCommand { get; }
    public ICommand MoveStepDownCommand { get; }
    public ICommand NewProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }
    public ICommand ExportProfileCommand { get; }
    public ICommand UseCurrentAppCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand StopAllCommand { get; }
    public ICommand PassThroughCommand { get; }
    public ICommand PreviewPopupCommand { get; }
    public ICommand ShowMoreCommand { get; }
    public ICommand LoadSamplesCommand { get; }

    // ------------------------------------------------------------------ refresh helpers

    /// <summary>Something was edited: save (debounced) and re-apply settings.</summary>
    public void Edited()
    {
        Controller.ApplySettings();
        Controller.MarkDirty();
    }

    /// <summary>Called after edits settle: refresh list texts that are not change-notified.</summary>
    public void RefreshDisplays()
    {
        StepBlocks.Layout(Steps);
        foreach (var r in Config.Macros.SelectMany(m => m.Steps).OfType<RunMacroStep>())
            r.MacroName = Config.FindMacro(r.MacroId)?.Name ?? "";
        RefreshLibrary();
        RefreshGroups();
        Raise(nameof(SelectedMacroInfo));
        if (!MacroModeOptions.SequenceEqual(_lastMacroModes)) { _lastMacroModes = MacroModeOptions; Raise(nameof(MacroModeOptions)); }
        Raise(nameof(SelectedProfileInfo));
        if (!ProfileModes.SequenceEqual(_lastProfileModes)) { _lastProfileModes = ProfileModes; Raise(nameof(ProfileModes)); }
        Raise(nameof(ContextText));
        StepsDisplayChanged?.Invoke();
    }

    /// <summary>The steps list should redraw its summaries.</summary>
    public event Action? StepsDisplayChanged;

    private void RefreshGroups()
    {
        var groups = Config.Macros.Select(m => m.Group).Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g).ToList();
        groups.Insert(0, AllGroups);
        if (groups.SequenceEqual(Groups)) return;
        var keep = GroupFilter;
        Groups.Clear();
        foreach (var g in groups) Groups.Add(g);
        _groupFilter = Groups.Contains(keep) ? keep : AllGroups;
        Raise(nameof(GroupFilter));
    }

    private void ReloadCollections()
    {
        Macros.Clear();
        foreach (var m in Config.Macros) Macros.Add(m);
        Profiles.Clear();
        foreach (var p in Config.Profiles) Profiles.Add(p);
        SelectedProfile ??= Profiles.FirstOrDefault();
        RefreshGroups();
    }

    private void RebindMacro()
    {
        var m = _selectedMacro;
        _selectedMacro = null;
        Raise(nameof(SelectedMacro));
        _selectedMacro = m;
        Raise(nameof(SelectedMacro));
    }

    private void RebindProfile()
    {
        var p = _selectedProfile;
        _selectedProfile = null;
        Raise(nameof(SelectedProfile));
        _selectedProfile = p;
        Raise(nameof(SelectedProfile));
        Raise(nameof(SelectedProfileInfo));
    }
}
