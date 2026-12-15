using Microsoft.Win32;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Main View Model
    /// </summary>
    public class MainViewModel : ViewModel, IDisposable
    {
        #region Fields

        private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
        private Computer _computer;
        private readonly IComputerService _computerService;
        private readonly IHotkeyService _hotKeyService;
        private readonly Func<bool> _serviceInstalled;
        private bool _isOptimizationKeyValid;
        private volatile bool _isOptimizationRunning;
        private int _disposed;
        private int _optimizationGate;
        private int _optimizationRequestId;
        private volatile bool _publishingCompletion;
        private volatile bool _resettingSettings;
        private double _fontSizeMinimum = 12;
        private double _fontSizeMaximum = 18;
        private readonly object _lifecycleLock = new object();
        private readonly object _priorityLock = new object();
        private readonly ManualResetEvent _optimizationCompleted = new ManualResetEvent(true);
        private readonly CancellationToken _monitorToken;
        private Thread _appMonitor;
        private Thread _computerMonitor;
        private Hotkey _registeredHotkey;
        internal bool LastOptimizationSucceeded { get; private set; }
        private bool _isReiniziliating;
        private DateTimeOffset _lastAutoOptimizationByInterval = DateTimeOffset.Now;
        private DateTimeOffset _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
        private byte _optimizationProgressPercentage;
        private string _optimizationProgressStep = Localizer.String.Optimize;
        private byte _optimizationProgressTotal = byte.MaxValue;
        private byte _optimizationProgressValue = byte.MinValue;
        private string _selectedProcess;
        private DispatcherTimer _settingsSaveTimer;
        private int _settingsSavePending;
        private Enums.Priority? _appliedRunOnPriority;
        private bool _windowBoundsSubscribed;
        private int _windowVisible;
        private const int VisibleMemoryPollMilliseconds = 5000;
        private const int HiddenMemoryPollMilliseconds = 15000;
        private ObservableCollection<ObservableItem<bool>> _trayIconItems;
        private ObservableCollection<SolidColorBrush> _brushes;
        private ObservableCollection<ObservableItem<bool>> _memoryAreaItems;
        private Enums.Memory.Areas _memoryAreaSupport;
        private string _memoryAreaLanguage;

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="MainViewModel" /> class.
        /// </summary>
        /// <param name="computerService">Computer service</param>
        /// <param name="hotKeyService">Hotkey service.</param>
        /// <param name="notificationService">Notification service</param>
        public MainViewModel(IComputerService computerService, IHotkeyService hotKeyService, INotificationService notificationService)
            : this(computerService, hotKeyService, notificationService, true) { }

        internal MainViewModel(IComputerService computerService, IHotkeyService hotKeyService, INotificationService notificationService, bool startMonitors, Func<bool> serviceInstalled = null)
            : base(notificationService)
        {
            _monitorToken = _cancellationTokenSource.Token;
            _computerService = computerService;
            _hotKeyService = hotKeyService;
            _serviceInstalled = serviceInstalled ?? (() => WinService.IsInstalled);
            _appliedRunOnPriority = Settings.RunOnPriority;

            if (startMonitors && WpfApplication.Current != null)
                SubscribeWindowBoundsNotifications();

            Settings.SaveFailed += OnSettingsSaveFailed;

            // Commands
            AddProcessToExclusionListCommand = new RelayCommand<string>(AddProcessToExclusionList, () => CanAddProcessToExclusionList);
            OptimizeCommand = new RelayCommand(() => OptimizeAsync(Enums.Memory.Optimization.Reason.Manual), () => CanOptimize);
            RemoveProcessFromExclusionListCommand = new RelayCommand<string>(RemoveProcessFromExclusionList);
            ResetSettingsToDefaultConfigurationCommand = new RelayCommand(ResetSettingsToDefaultConfiguration, () => CanResetSettings);
            RestoreOptimizationPresetCommand = new RelayCommand(() => OptimizationLevel = OptimizationLevel, () => CanResetSettings && UseCustomMemoryAreas);

            // Properties
            FontSize = Settings.FontSize;
            MemoryUsageThresholds = Enumerable.Range(1, 99).Select(number => (byte)number).ToList();

            // Models
            Computer = new Computer();

            if (App.IsInDesignMode)
            {
                _computerService = new ComputerService();
                _hotKeyService = new HotkeyService();


                Computer.OperatingSystem.IsWindows81OrGreater = true;
                Computer.OperatingSystem.IsWindows8OrGreater = true;
                Computer.OperatingSystem.IsWindowsVistaOrGreater = true;
                Computer.OperatingSystem.IsWindowsXpOrGreater = true;
                IsOptimizationKeyValid = true;
            }
            else
            {
                _computerService.OnOptimizeProgressUpdate += OnOptimizeProgressUpdate;

                Computer.OperatingSystem = _computerService.OperatingSystem;
                UseHotkey = Settings.UseHotkey;

                Computer.Memory = _computerService.Memory;
                if (startMonitors) MonitorAsync();
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets or sets a value indicating whether [always on top].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [always on top]; otherwise, <c>false</c>.
        /// </value>
        public bool AlwaysOnTop
        {
            get { return Settings.AlwaysOnTop; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AlwaysOnTop = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the automatic optimization interval.
        /// </summary>
        /// <value>
        /// The automatic optimization interval.
        /// </value>
        public int AutoOptimizationInterval
        {
            get { return Settings.AutoOptimizationInterval; }
            set
            {
                var normalized = Math.Max(0, Math.Min(168, value));
                var changed = Settings.AutoOptimizationInterval != normalized;
                _lastAutoOptimizationByInterval = DateTimeOffset.Now;
                Settings.AutoOptimizationInterval = normalized;
                RaisePropertyChanged();
                RaisePropertyChanged(() => AutoOptimizationMemoryIntervalDescription);
                if (changed) QueueSettingsSave();
            }
        }

        /// <summary>
        /// Gets or sets the automatic optimization memory usage.
        /// </summary>
        /// <value>
        /// The automatic optimization memory usage.
        /// </value>
        public int AutoOptimizationMemoryUsage
        {
            get { return Settings.AutoOptimizationMemoryUsage; }
            set
            {
                var normalized = Math.Max(0, Math.Min(100, value));
                var changed = Settings.AutoOptimizationMemoryUsage != normalized;
                _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
                Settings.AutoOptimizationMemoryUsage = normalized;
                RaisePropertyChanged();
                RaisePropertyChanged(() => AutoOptimizationMemoryUsageDescription);
                if (changed) QueueSettingsSave();
            }
        }

        /// <summary>
        /// Gets the automatic optimization memory interval description.
        /// </summary>
        /// <value>
        /// The automatic optimization memory interval description.
        /// </value>
        public string AutoOptimizationMemoryIntervalDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.EveryHour, AutoOptimizationInterval); }
        }

        /// <summary>
        /// Gets the automatic optimization memory usage description.
        /// </summary>
        /// <value>
        /// The automatic optimization memory usage description.
        /// </value>
        public string AutoOptimizationMemoryUsageDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.WhenFreePhysicalMemoryIsBelow, AutoOptimizationMemoryUsage); }
        }

        /// <summary>
        /// Gets the automatic optimization memory usage warning.
        /// </summary>
        /// <value>
        /// The automatic optimization memory usage warning.
        /// </value>
        public string AutoOptimizationMemoryUsageWarning
        {
            get { return string.Format(Localizer.Culture, Localizer.String.AutoOptimizationInterval, Constants.App.AutoOptimizationMemoryUsageInterval); }
        }

        /// <summary>
        /// Gets the brushes.
        /// </summary>
        /// <value>
        /// The brushes.
        /// </value>
        public ObservableCollection<SolidColorBrush> Brushes
        {
            get
            {
                if (_brushes == null)
                    _brushes = new ObservableCollection<SolidColorBrush>(App.IsInDesignMode ? new List<SolidColorBrush> { System.Windows.Media.Brushes.White } : ThemeManager.Brushes);
                return _brushes;
            }
        }

        /// <summary>
        /// Gets a value indicating whether this instance can add process to exclusion list.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance can add process to exclusion list; otherwise, <c>false</c>.
        /// </value>
        public bool CanAddProcessToExclusionList
        {
            get { return SelectedProcess != null; }
        }

        /// <summary>
        /// Gets a value indicating whether this instance can optimize.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance can optimize; otherwise, <c>false</c>.
        /// </value>
        public bool CanOptimize
        {
            get { return _disposed == 0 && !_publishingCompletion && !_resettingSettings && MemoryAreas != Enums.Memory.Areas.None && !IsOptimizationRunning && Thread.VolatileRead(ref _optimizationGate) == 0; }
        }

        internal bool CanResetSettings
        {
            get { return _disposed == 0 && !_publishingCompletion && !_resettingSettings && !IsBusy && !IsOptimizationRunning && Thread.VolatileRead(ref _optimizationGate) == 0; }
        }

        /// <summary>
        /// Gets a value indicating whether this instance can run on startup.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance can run on startup; otherwise, <c>false</c>.
        /// </value>
        public bool CanRunOnStartup
        {
            get { return !WinService.IsInstalled; }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [close after optimization].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [close after optimization]; otherwise, <c>false</c>.
        /// </value>
        public bool CloseAfterOptimization
        {
            get { return Settings.CloseAfterOptimization; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CloseAfterOptimization = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [close to the notification area].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [close to the notification area]; otherwise, <c>false</c>.
        /// </value>
        public bool CloseToTheNotificationArea
        {
            get { return Settings.CloseToTheNotificationArea; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CloseToTheNotificationArea = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [compact mode].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [compact mode]; otherwise, <c>false</c>.
        /// </value>
        public bool CompactMode
        {
            get { return Settings.CompactMode; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CompactMode = value;
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => Title);
                    RaisePropertyChanged(() => WindowWidth);

                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [create start menu shortcut].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [create start menu shortcut]; otherwise, <c>false</c>.
        /// </value>
        public bool CreateStartMenuShortcut
        {
            get { return Settings.CreateStartMenuShortcut; }
            set
            {
                try
                {
                    IsBusy = true;

                    DesktopSettings.ChangeShortcut(value);
                }
                catch (Exception error)
                {
                    Logger.Error(error);
                    Notify(error.GetMessage(), icon: Enums.Icon.Notification.Error);
                }
                finally
                {
                    RaisePropertyChanged();
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the computer.
        /// </summary>
        /// <value>
        /// The computer.
        /// </value>
        public Computer Computer
        {
            get { return _computer; }
            private set
            {
                _computer = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the size of the font.
        /// </summary>
        /// <value>
        /// The size of the font.
        /// </value>
        public double FontSize
        {
            get { return Settings.FontSize; }
            set
            {
                var normalized = double.IsNaN(value) || double.IsInfinity(value) || value <= 0
                    ? 14d
                    : Math.Max(10d, Math.Min(72d, value));
                var changed = Math.Abs(Settings.FontSize - normalized) > double.Epsilon;
                if (changed) Settings.FontSize = normalized;
                RefreshFontSize();
                if (changed) QueueSettingsSave();
            }
        }

        /// <summary>Gets the smallest font represented by this session's slider.</summary>
        public double FontSizeMinimum { get { return _fontSizeMinimum; } }

        /// <summary>Gets the largest font represented by this session's slider.</summary>
        public double FontSizeMaximum { get { return _fontSizeMaximum; } }

        /// <summary>Gets the compact window width, independent of process-name length.</summary>
        public double WindowWidth
        { get { return Math.Min(System.Windows.SystemParameters.WorkArea.Width, 372 * Math.Max(1, FontSize / 14)); } }

        /// <summary>Gets the bounded viewport while preserving readable custom fonts.</summary>
        public double WindowMaximumHeight
        { get { return Math.Min(System.Windows.SystemParameters.WorkArea.Height, 960 * Math.Max(1, FontSize / 14)); } }

        private void RefreshFontSize()
        {
            var actual = Settings.FontSize;
            _fontSizeMinimum = Math.Min(_fontSizeMinimum, Math.Floor(actual));
            _fontSizeMaximum = Math.Max(_fontSizeMaximum, Math.Ceiling(actual));
            RaisePropertyChanged(() => FontSizeMinimum);
            RaisePropertyChanged(() => FontSizeMaximum);
            if (WpfApplication.Current != null)
                WpfApplication.Current.Dispatcher.Invoke((Action)(() => WpfApplication.Current.Resources["FontSize"] = actual));
            RaisePropertyChanged(() => FontSize);
            RaisePropertyChanged(() => WindowWidth);
            RaisePropertyChanged(() => WindowMaximumHeight);
        }

        /// <summary>
        /// Gets or sets a value indicating whether optimization key is valid.
        /// </summary>
        /// <value>
        ///   <c>true</c> if optimization key is valid; otherwise, <c>false</c>.
        /// </value>
        public bool IsOptimizationKeyValid
        {
            get { return _isOptimizationKeyValid; }
            set
            {
                _isOptimizationKeyValid = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether is optimization running.
        /// </summary>
        /// <value>
        ///   <c>true</c> if is optimization running; otherwise, <c>false</c>.
        /// </value>
        public bool IsOptimizationRunning
        {
            get { return _isOptimizationRunning; }
            set
            {
                _isOptimizationRunning = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the keyboard keys.
        /// </summary>
        /// <value>
        /// The keyboard keys.
        /// </value>
        public List<Key> KeyboardKeys
        {
            get
            {
                return _hotKeyService.Keys;
            }
        }

        /// <summary>
        /// Gets the keyboard modifiers.
        /// </summary>
        /// <value>
        /// The keyboard modifiers.
        /// </value>
        public Dictionary<ModifierKeys, string> KeyboardModifiers
        {
            get
            {
                return _hotKeyService.Modifiers;
            }
        }

        /// <summary>
        /// Gets or sets the language.
        /// </summary>
        /// <value>
        /// The language.
        /// </value>
        public Language Language
        {
            get
            {
                return Localizer.Language;
            }
            set
            {
                try
                {
                    IsBusy = true;

                    if (Localizer.Language != null && Localizer.Language.Equals(value))
                        return;

                    Localizer.Language = value;

                    if (!App.IsInDesignMode)
                    {
                        Memory sample;
                        if (_computerService.TryGetMemory(out sample)) Computer.Memory = sample;
                        RaisePropertyChanged(() => Computer);

                        _trayIconItems = null;

                        NotificationService.Initialize();
                        NotificationService.Update(Computer.Memory, IsOptimizationRunning);
                    }

                    RaisePropertyChanged(string.Empty);

                    if (OnLanguageChangeCompleted != null)
                    {
                        WpfApplication.Current.Dispatcher.Invoke((Action)delegate
                        {
                            OnLanguageChangeCompleted();
                        });
                    }
                }
                catch (Exception e)
                {
                    NotificationService.Notify(e.GetMessage());
                    Logger.Error(e);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>Gets the named optimization presets.</summary>
        public Dictionary<Enums.Memory.Optimization.Level, string> OptimizationLevels
        {
            get
            {
                return new Dictionary<Enums.Memory.Optimization.Level, string>
                {
                    { Enums.Memory.Optimization.Level.Light, Localizer.String.OptimizationLight },
                    { Enums.Memory.Optimization.Level.Standard, Localizer.String.OptimizationStandard },
                    { Enums.Memory.Optimization.Level.Deep, Localizer.String.OptimizationDeep }
                };
            }
        }

        /// <summary>Gets or sets the preset used by every desktop optimization entry point.</summary>
        public Enums.Memory.Optimization.Level OptimizationLevel
        {
            get { return Settings.OptimizationLevel; }
            set
            {
                if (!Enum.IsDefined(typeof(Enums.Memory.Optimization.Level), value) || (value == Settings.OptimizationLevel && !UseCustomMemoryAreas)) return;
                lock (Settings.SyncRoot)
                {
                    Settings.OptimizationLevel = value;
                    Settings.UseCustomMemoryAreas = false;
                }
                Settings.Save();
                RaisePropertyChanged();
                RefreshMemorySelection();
            }
        }

        /// <summary>Gets the user-facing explanation of the active preset.</summary>
        public string OptimizationLevelDescription
        {
            get
            {
                if (UseCustomMemoryAreas) return Localizer.String.OptimizationCustomDescription;
                switch (OptimizationLevel)
                {
                    case Enums.Memory.Optimization.Level.Light: return Localizer.String.OptimizationLightDescription;
                    case Enums.Memory.Optimization.Level.Deep: return Localizer.String.OptimizationDeepDescription;
                    default: return Localizer.String.OptimizationStandardDescription;
                }
            }
        }

        /// <summary>Gets the supported actions that the selected preset will execute.</summary>
        public Enums.Memory.Areas MemoryAreas
        { get { return OptimizationPolicy.GetConfiguredAreas(Computer.OperatingSystem); } }

        /// <summary>Gets whether the memory regions have been manually adjusted.</summary>
        public bool UseCustomMemoryAreas { get { return Settings.UseCustomMemoryAreas; } }

        /// <summary>Gets the memory region heading, including manual-selection status.</summary>
        public string MemoryAreaHeader
        { get { return Localizer.String.MemoryAreas + (UseCustomMemoryAreas ? " · " + Localizer.String.OptimizationCustom : string.Empty); } }

        /// <summary>Gets the editable, capability-filtered memory regions.</summary>
        public ObservableCollection<ObservableItem<bool>> MemoryAreaItems
        {
            get
            {
                var supported = OptimizationPolicy.SupportedAreas(Computer.OperatingSystem);
                var language = Localizer.Language.Name;
                if (_memoryAreaItems != null && _memoryAreaSupport == supported && _memoryAreaLanguage == language) return _memoryAreaItems;
                var names = new Dictionary<Enums.Memory.Areas, string>
                {
                    { Enums.Memory.Areas.CombinedPageList, Localizer.String.CombinedPageList },
                    { Enums.Memory.Areas.ModifiedFileCache, Localizer.String.ModifiedFileCache },
                    { Enums.Memory.Areas.ModifiedPageList, Localizer.String.ModifiedPageList },
                    { Enums.Memory.Areas.RegistryCache, Localizer.String.RegistryCache },
                    { Enums.Memory.Areas.StandbyList, Localizer.String.StandbyList },
                    { Enums.Memory.Areas.StandbyListLowPriority, Localizer.String.StandbyListLowPriority },
                    { Enums.Memory.Areas.SystemFileCache, Localizer.String.SystemFileCache },
                    { Enums.Memory.Areas.WorkingSet, Localizer.String.WorkingSet }
                };
                _memoryAreaSupport = supported;
                _memoryAreaLanguage = language;
                _memoryAreaItems = new ObservableCollection<ObservableItem<bool>>(names.OrderBy(pair => pair.Value)
                    .Select(pair => new ObservableItem<bool>(pair.Value, () => (MemoryAreas & pair.Key) != 0,
                        value => SetMemoryArea(pair.Key, value), (supported & pair.Key) != 0)));
                return _memoryAreaItems;
            }
        }

        private void SetMemoryArea(Enums.Memory.Areas area, bool enabled)
        {
            if (!CanResetSettings || (OptimizationPolicy.SupportedAreas(Computer.OperatingSystem) & area) == 0) return;
            lock (Settings.SyncRoot)
            {
                var areas = MemoryAreas;
                if (((areas & area) != 0) == enabled) return;
                areas = enabled ? areas | area : areas & ~area;
                if (enabled && area == Enums.Memory.Areas.StandbyList) areas &= ~Enums.Memory.Areas.StandbyListLowPriority;
                if (enabled && area == Enums.Memory.Areas.StandbyListLowPriority) areas &= ~Enums.Memory.Areas.StandbyList;
                Settings.CustomMemoryAreas = areas;
                Settings.UseCustomMemoryAreas = areas != OptimizationPolicy.GetAreas(OptimizationLevel, Computer.OperatingSystem);
            }
            Settings.Save();
            RefreshMemorySelection();
        }

        private void RefreshMemorySelection()
        {
            if (_memoryAreaItems != null)
                foreach (var item in _memoryAreaItems) item.RaisePropertyChanged("Value");
            RaisePropertyChanged(() => UseCustomMemoryAreas);
            RaisePropertyChanged(() => MemoryAreaHeader);
            RaisePropertyChanged(() => OptimizationLevelDescription);
            RaisePropertyChanged(() => MemoryAreaItems);
            RaisePropertyChanged(() => MemoryAreas);
            RaisePropertyChanged(() => CanOptimize);
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// Gets the memory usage thresholds.
        /// </summary>
        /// <value>
        /// The memory usage thresholds.
        /// </value>
        public List<byte> MemoryUsageThresholds { get; private set; }

        /// <summary>
        /// Gets or sets the optimization key.
        /// </summary>
        /// <value>
        /// The optimization key.
        /// </value>
        public Key OptimizationKey
        {
            get { return Settings.OptimizationKey; }
            set
            {
                try
                {
                    IsBusy = true;

                    RegisterOptimizationHotkey(Settings.OptimizationModifiers, value);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the optimization modifiers.
        /// </summary>
        /// <value>
        /// The optimization modifiers.
        /// </value>
        public ModifierKeys OptimizationModifiers
        {
            get { return Settings.OptimizationModifiers; }
            set
            {
                try
                {
                    IsBusy = true;

                    RegisterOptimizationHotkey(value, Settings.OptimizationKey);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the optimization progress percentage.
        /// </summary>
        /// <value>
        /// The optimization progress percentage.
        /// </value>
        public byte OptimizationProgressPercentage
        {
            get { return _optimizationProgressPercentage; }
            set
            {
                _optimizationProgressPercentage = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the optimization progress step.
        /// </summary>
        /// <value>
        /// The optimization progress step.
        /// </value>
        public string OptimizationProgressStep
        {
            get { return _optimizationProgressStep; }
            set
            {
                _optimizationProgressStep = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the optimization progress total.
        /// </summary>
        /// <value>
        /// The optimization progress total.
        /// </value>
        public byte OptimizationProgressTotal
        {
            get { return _optimizationProgressTotal; }
            set
            {
                _optimizationProgressTotal = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the optimization progress value.
        /// </summary>
        /// <value>
        /// The optimization progress value.
        /// </value>
        public byte OptimizationProgressValue
        {
            get { return _optimizationProgressValue; }
            set
            {
                _optimizationProgressValue = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Physical Memory Header
        /// </summary>
        public string PhysicalMemoryHeader
        {
            get
            {
                return string.Format(Localizer.Culture, "{0} ({1:0.#} {2})", Localizer.String.PhysicalMemory, Computer.Memory.Physical.Total.Value, Computer.Memory.Physical.Total.Unit);
            }
        }

        /// <summary>
        /// Gets the processes.
        /// </summary>
        /// <value>
        /// The processes.
        /// </value>
        public ObservableCollection<string> Processes
        {
            get
            {
                var names = new List<string>();
                var exclusions = Settings.GetProcessExclusions();
                foreach (var process in Process.GetProcesses())
                {
                    using (process)
                    {
                        try
                        {
                            var name = process.ProcessName;
                            if (!name.Equals(Constants.App.ExecutableName, StringComparison.OrdinalIgnoreCase) &&
                                !name.Equals(Constants.App.Name, StringComparison.OrdinalIgnoreCase) &&
                                !exclusions.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                        }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                }
                var result = new ObservableCollection<string>(names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
                if (!result.Contains(SelectedProcess, StringComparer.OrdinalIgnoreCase)) SelectedProcess = result.FirstOrDefault();
                return result;
            }
        }

        /// <summary>
        /// Gets or sets the process exclusion list.
        /// </summary>
        /// <value>
        /// The process exclusion list.
        /// </value>
        public ObservableCollection<string> ProcessExclusionList
        {
            get { return new ObservableCollection<string>(Settings.GetProcessExclusions()); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [run on low priority].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [run on low priority]; otherwise, <c>false</c>.
        /// </value>
        public bool RunOnLowPriority
        {
            get { return Settings.RunOnPriority == Enums.Priority.Low; }
            set
            {
                try
                {
                    IsBusy = true;

                    var priority = value ? Enums.Priority.Low : Enums.Priority.Normal;

                    lock (_priorityLock)
                    {
                        Settings.RunOnPriority = priority;
                        App.SetPriority(priority);
                        _appliedRunOnPriority = priority;
                    }

                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [run on startup].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [run on startup]; otherwise, <c>false</c>.
        /// </value>
        public bool RunOnStartup
        {
            get { return Settings.RunOnStartup; }
            set
            {
                try
                {
                    IsBusy = true;

                    DesktopSettings.ChangeStartup(value);
                }
                catch (Exception error)
                {
                    Logger.Error(error);
                    Notify(error.GetMessage(), icon: Enums.Icon.Notification.Error);
                }
                finally
                {
                    RaisePropertyChanged();
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the selected process.
        /// </summary>
        /// <value>
        /// The selected process.
        /// </value>
        public string SelectedProcess
        {
            get { return _selectedProcess; }
            set
            {
                _selectedProcess = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the setting items.
        /// </summary>
        /// <value>
        /// The setting items.
        /// </value>
        public ObservableCollection<ObservableItem<bool>> SettingItems
        {
            get
            {
                var items = new List<ObservableItem<bool>>
                {
                   new ObservableItem<bool>(Localizer.String.AlwaysOnTop, () => AlwaysOnTop, value => AlwaysOnTop = value),
                   new ObservableItem<bool>(Localizer.String.CloseAfterOptimization, () => CloseAfterOptimization, value => CloseAfterOptimization = value),
                   new ObservableItem<bool>(Localizer.String.CloseToTheNotificationArea, () => CloseToTheNotificationArea, value => CloseToTheNotificationArea = value),
                   new ObservableItem<bool>(Localizer.String.CreateStartMenuShortcut, () => CreateStartMenuShortcut, value => CreateStartMenuShortcut = value),
                   new ObservableItem<bool>(Localizer.String.RunOnLowPriority, () => RunOnLowPriority, value => RunOnLowPriority = value),
                   new ObservableItem<bool>(Localizer.String.RunOnStartup, () => RunOnStartup, value => RunOnStartup = value, CanRunOnStartup),
                   new ObservableItem<bool>(Localizer.String.ShowOptimizationNotifications, () => ShowOptimizationNotifications, value => ShowOptimizationNotifications = value),
                   new ObservableItem<bool>(Localizer.String.ShowVirtualMemory, () => ShowVirtualMemory, value => ShowVirtualMemory = value),
                   new ObservableItem<bool>(Localizer.String.StartMinimized, () => StartMinimized, value => StartMinimized = value)
                }
                .OrderBy(item => item.Name)
                .ToList();

                // The settings grid has two columns; append the hotkey option last so it
                // fills the bottom-right cell instead of floating in a separate left row.
                if (Computer.OperatingSystem.HasHotkeyManager)
                    items.Add(new ObservableItem<bool>(Localizer.String.OptimizationHotkey, () => UseHotkey, value => UseHotkey = value));

                return new ObservableCollection<ObservableItem<bool>>(items);
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [show optimization notifications].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [show optimization notifications]; otherwise, <c>false</c>.
        /// </value>
        public bool ShowOptimizationNotifications
        {
            get { return Settings.ShowOptimizationNotifications; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.ShowOptimizationNotifications = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [show virtual memory].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [show virtual memory]; otherwise, <c>false</c>.
        /// </value>
        public bool ShowVirtualMemory
        {
            get { return Settings.ShowVirtualMemory; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.ShowVirtualMemory = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => WindowMaximumHeight);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [start minimized].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [start minimized]; otherwise, <c>false</c>.
        /// </value>
        public bool StartMinimized
        {
            get { return Settings.StartMinimized; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.StartMinimized = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating can [use hotkey].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [use hotkey]; otherwise, <c>false</c>.
        /// </value>
        public bool UseHotkey
        {
            get { return Settings.UseHotkey; }
            set
            {
                if (Settings.UseHotkey == value && (!value || _registeredHotkey != null))
                {
                    RaisePropertyChanged();
                    return;
                }

                try
                {
                    IsBusy = true;

                    // A failed unregister leaves the previous enabled state visible and retryable.
                    if (!value) UnregisterOptimizationHotkey();
                    Settings.UseHotkey = value;
                    Settings.Save();
                    if (value) RegisterOptimizationHotkey(Settings.OptimizationModifiers, Settings.OptimizationKey);
                }
                catch (Exception error)
                {
                    Logger.Error(error);
                    Notify(error.GetMessage(), icon: Enums.Icon.Notification.Error);
                }
                finally
                {
                    RaisePropertyChanged();
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the title.
        /// </summary>
        public string Title
        {
            get
            {
                var beta = App.IsInDebugMode ? "\u200E‎ (BETA)\u200E" : null;
                var version = App.IsInDesignMode ? Assembly.GetExecutingAssembly().GetName().Version : App.Version;

                return CompactMode
                    ? string.Format(Localizer.Culture, "{0}{1}", Constants.App.DisplayName, beta)
                    : string.Format(Localizer.Culture, "{0} {1}{2}", Constants.App.DisplayName, string.Format(Localizer.Culture, Constants.App.VersionFormat, version.Major, version.Minor, version.Build), beta);
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon background.
        /// </summary>
        /// <value>
        /// The color of the tray icon background.
        /// </value>
        public Brush TrayIconBackgroundColor
        {
            get
            {
                if (App.IsInDesignMode)
                    return System.Windows.Media.Brushes.White;

                var brush = Settings.TrayIconBackgroundColor as System.Drawing.SolidBrush;

                if (brush == null)
                    return Brushes.FirstOrDefault(b => b.Color == Colors.White) ?? Brushes.First();

                return Brushes.FirstOrDefault(mediaBrush => mediaBrush.Color.IsEquals(brush.Color))
                    ?? Brushes.FirstOrDefault(b => b.Color == Colors.White)
                    ?? Brushes.First();
            }
            set
            {
                if (value == null)
                    return;

                Settings.TrayIconBackgroundColor = value.ToBrush();
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon on the danger level.
        /// </summary>
        /// <value>
        /// The color of the tray icon on the danger level.
        /// </value>
        public Brush TrayIconDangerColor
        {
            get
            {
                if (App.IsInDesignMode)
                    return System.Windows.Media.Brushes.White;

                var brush = Settings.TrayIconDangerColor as System.Drawing.SolidBrush;

                if (brush == null)
                    return Brushes.FirstOrDefault(b => b.Color == Colors.DarkRed) ?? Brushes.First();

                return Brushes.FirstOrDefault(mediaBrush => mediaBrush.Color.IsEquals(brush.Color))
                    ?? Brushes.FirstOrDefault(b => b.Color == Colors.DarkRed)
                    ?? Brushes.First();
            }
            set
            {
                if (value == null)
                    return;

                Settings.TrayIconDangerColor = value.ToBrush();
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the tray icon danger level value.
        /// </summary>
        /// <value>
        /// The tray icon danger level value.
        /// </value>
        public byte TrayIconDangerLevel
        {
            get { return Settings.TrayIconDangerLevel; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconDangerLevel = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [tray icon optimize on middle mouse click].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [tray icon optimize on middle mouse click]; otherwise, <c>false</c>.
        /// </value>
        public bool TrayIconOptimizeOnMiddleMouseClick
        {
            get { return Settings.TrayIconOptimizeOnMiddleMouseClick; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconOptimizeOnMiddleMouseClick = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon optimizing.
        /// </summary>
        /// <value>
        /// The color of the tray icon optimizing.
        /// </value>
        public Brush TrayIconOptimizingColor
        {
            get
            {
                if (App.IsInDesignMode)
                    return System.Windows.Media.Brushes.White;

                var brush = Settings.TrayIconOptimizingColor as System.Drawing.SolidBrush;

                if (brush == null)
                    return Brushes.FirstOrDefault(b => b.Color == Colors.DimGray) ?? Brushes.First();

                return Brushes.FirstOrDefault(mediaBrush => mediaBrush.Color.IsEquals(brush.Color))
                    ?? Brushes.FirstOrDefault(b => b.Color == Colors.DimGray)
                    ?? Brushes.First();
            }
            set
            {
                if (value == null)
                    return;

                Settings.TrayIconOptimizingColor = value.ToBrush();
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the tray icon items.
        /// </summary>
        /// <value>
        /// The tray icon items.
        /// </value>
        public ObservableCollection<ObservableItem<bool>> TrayIconItems
        {
            get
            {
                if (_trayIconItems == null)
                {
                    _trayIconItems = new ObservableCollection<ObservableItem<bool>>
                    (
                        new List<ObservableItem<bool>>
                        {
                            new ObservableItem<bool>(Localizer.String.OptimizeOnMiddleMouseClick, () => TrayIconOptimizeOnMiddleMouseClick, value => TrayIconOptimizeOnMiddleMouseClick = value)
                        }
                    );
                }
                return _trayIconItems;
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [tray icon show memory usage].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [tray icon show memory usage]; otherwise, <c>false</c>.
        /// </value>
        public bool TrayIconShowMemoryUsage
        {
            get { return Settings.TrayIconShowMemoryUsage; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconShowMemoryUsage = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon text.
        /// </summary>
        /// <value>
        /// The color of the tray icon text.
        /// </value>
        public Brush TrayIconTextColor
        {
            get
            {
                if (App.IsInDesignMode)
                    return System.Windows.Media.Brushes.White;

                var brush = Settings.TrayIconTextColor as System.Drawing.SolidBrush;

                if (brush == null)
                    return Brushes.FirstOrDefault(b => b.Color == Colors.White) ?? Brushes.First();

                return Brushes.FirstOrDefault(mediaBrush => mediaBrush.Color.IsEquals(brush.Color))
                    ?? Brushes.FirstOrDefault(b => b.Color == Colors.White)
                    ?? Brushes.First();
            }
            set
            {
                if (value == null)
                    return;

                Settings.TrayIconTextColor = value.ToBrush();
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [tray icon use transparent background].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [tray icon use transparent background]; otherwise, <c>false</c>.
        /// </value>
        public bool TrayIconUseTransparentBackground
        {
            get { return Settings.TrayIconUseTransparentBackground; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconUseTransparentBackground = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon on the warning level.
        /// </summary>
        /// <value>
        /// The color of the tray icon on the warning level.
        /// </value>
        public Brush TrayIconWarningColor
        {
            get
            {
                if (App.IsInDesignMode)
                    return System.Windows.Media.Brushes.White;

                var brush = Settings.TrayIconWarningColor as System.Drawing.SolidBrush;

                if (brush == null)
                    return Brushes.FirstOrDefault(b => b.Color == Colors.DarkRed) ?? Brushes.First();

                return Brushes.FirstOrDefault(mediaBrush => mediaBrush.Color.IsEquals(brush.Color))
                  ?? Brushes.FirstOrDefault(b => b.Color == Colors.DarkRed)
                  ?? Brushes.First();
            }
            set
            {
                if (value == null)
                    return;

                Settings.TrayIconWarningColor = value.ToBrush();
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the tray icon warning level value.
        /// </summary>
        /// <value>
        /// The tray icon warning level value.
        /// </value>
        public byte TrayIconWarningLevel
        {
            get { return Settings.TrayIconWarningLevel; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconWarningLevel = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Virtual Memory Header
        /// </summary>
        public string VirtualMemoryHeader
        {
            get
            {
                return string.Format(Localizer.Culture, "{0} ({1:0.#} {2})", Localizer.String.VirtualMemory, Computer.Memory.Virtual.Total.Value, Computer.Memory.Virtual.Total.Unit);
            }
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!disposing) return;
            try { FlushPendingSettingsSave(); }
            catch (Exception error) { Logger.Error(error); }
            lock (_lifecycleLock)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                _cancellationTokenSource.Cancel();
            }
            Settings.SaveFailed -= OnSettingsSaveFailed;
            UnsubscribeWindowBoundsNotifications();
            _computerService.OnOptimizeProgressUpdate -= OnOptimizeProgressUpdate;
            if (_hotKeyService != null) _hotKeyService.Dispose();
            // Joining from the UI cannot block a worker on Dispatcher.Invoke: notifications only post.
            Action cleanup = () =>
            {
                if (_appMonitor != null && _appMonitor != Thread.CurrentThread) _appMonitor.Join();
                if (_computerMonitor != null && _computerMonitor != Thread.CurrentThread) _computerMonitor.Join();
                _optimizationCompleted.WaitOne();
                _cancellationTokenSource.Dispose();
                _optimizationCompleted.Dispose();
            };
            if ((_appMonitor == null || !_appMonitor.IsAlive) && (_computerMonitor == null || !_computerMonitor.IsAlive) && Thread.VolatileRead(ref _optimizationGate) == 0)
                cleanup();
            else
                ThreadPool.QueueUserWorkItem(_ => { try { cleanup(); } catch (Exception error) { Logger.Error(error); } });
        }

        #endregion

        #region Commands

        /// <summary>
        /// Gets the add process to exclusion list.
        /// </summary>
        /// <value>
        /// The add process to exclusion list.
        /// </value>
        public ICommand AddProcessToExclusionListCommand { get; private set; }

        /// <summary>
        /// Gets the optimize command.
        /// </summary>
        /// <value>
        /// The optimize command.
        /// </value>
        public ICommand OptimizeCommand { get; private set; }

        /// <summary>
        /// Gets the remove process from exclusion list command.
        /// </summary>
        /// <value>
        /// The remove process from exclusion list command.
        /// </value>
        public ICommand RemoveProcessFromExclusionListCommand { get; private set; }

        /// <summary>
        /// Gets the reset settings to default configuration command.
        /// </summary>
        /// <value>
        /// The reset settings to default configuration command.
        /// </value>
        public ICommand ResetSettingsToDefaultConfigurationCommand { get; private set; }

        /// <summary>Restores the selected level after manual memory-region changes.</summary>
        public ICommand RestoreOptimizationPresetCommand { get; private set; }

        #endregion

        #region Actions

        /// <summary>
        /// Occurs when [on add process to exclusion list command completed].
        /// </summary>
        public event Action<string> OnAddProcessToExclusionListCommandCompleted;

        /// <summary>
        /// Occurs when [on language change completed].
        /// </summary>
        public event Action OnLanguageChangeCompleted;

        /// <summary>
        /// Occurs when [on optimize command completed].
        /// </summary>
        public event EventHandler<OptimizationCompletedEventArgs> OnOptimizeCommandCompleted;

        /// <summary>
        /// Occurs when [on remove process from exclusion list command completed].
        /// </summary>
        public event Action OnRemoveProcessFromExclusionListCommandCompleted;

        #endregion

        #region Methods

        /// <summary>
        /// Adds the process to exclusion list.
        /// </summary>
        /// <param name="process">The process.</param>
        private void AddProcessToExclusionList(string process)
        {
            try
            {
                IsBusy = true;
                process = Settings.NormalizeProcessName(process);
                bool changed;
                lock (Settings.SyncRoot)
                {
                    changed = !string.IsNullOrWhiteSpace(process) && Settings.ProcessExclusionList.Add(process);
                    if (changed) Settings.Save();
                }
                if (!changed) return;
                RaisePropertyChanged(() => Processes);
                RaisePropertyChanged(() => ProcessExclusionList);
                DispatcherHelper.Post(() => { if (OnAddProcessToExclusionListCommandCompleted != null) OnAddProcessToExclusionListCommandCompleted(process); });
            }
            finally { IsBusy = false; }
        }

        /// <summary>
        /// Monitor App Resources
        /// </summary>
        private void MonitorApp()
        {
            while (!_monitorToken.WaitHandle.WaitOne(60000))
            {
                try
                {
                    if (IsBusy || _disposed != 0) continue;
                    ApplyRunOnPriority();
                    RunScheduledOptimizationCheck();
                }
                catch (Exception error) { Logger.Error(error); }
            }
        }

        private void ApplyRunOnPriority()
        {
            lock (_priorityLock)
            {
                var priority = Settings.RunOnPriority;
                if (_appliedRunOnPriority == priority) return;

                App.SetPriority(priority);
                _appliedRunOnPriority = priority;
            }
        }

        private void SubscribeWindowBoundsNotifications()
        {
            try
            {
                SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
                SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
                _windowBoundsSubscribed = true;
            }
            catch (Exception error) { Logger.Error(error); }
        }

        private void UnsubscribeWindowBoundsNotifications()
        {
            if (!_windowBoundsSubscribed) return;
            _windowBoundsSubscribed = false;
            try
            {
                SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
                SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
            }
            catch (Exception error) { Logger.Error(error); }
        }

        private void OnSystemDisplaySettingsChanged(object sender, EventArgs e)
        {
            RaiseWindowBoundsChanged();
        }

        private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Desktop || e.Category == UserPreferenceCategory.Window)
                RaiseWindowBoundsChanged();
        }

        private void RaiseWindowBoundsChanged()
        {
            DispatcherHelper.Post(() =>
            {
                if (_disposed != 0) return;
                RaisePropertyChanged(() => WindowWidth);
                RaisePropertyChanged(() => WindowMaximumHeight);
            });
        }

        internal void RunScheduledOptimizationCheck()
        {
            var interval = Settings.AutoOptimizationInterval;
            var memoryUsage = Settings.AutoOptimizationMemoryUsage;
            if ((interval <= 0 && memoryUsage <= 0) || IsBusy || _disposed != 0 || !CanOptimize || _serviceInstalled()) return;

            if (interval > 0 && DateTimeOffset.Now.Subtract(_lastAutoOptimizationByInterval).TotalHours >= interval)
            {
                if (OptimizeAsync(Enums.Memory.Optimization.Reason.Schedule))
                    _lastAutoOptimizationByInterval = DateTimeOffset.Now;
            }
            else if (memoryUsage > 0 && DateTimeOffset.Now.Subtract(_lastAutoOptimizationByMemoryUsage).TotalMinutes >= Constants.App.AutoOptimizationMemoryUsageInterval)
            {
                Memory sample;
                if (!_computerService.TryGetMemory(out sample) || sample.Physical.Free.Percentage >= memoryUsage) return;
                if (OptimizeAsync(Enums.Memory.Optimization.Reason.LowMemory))
                    _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
            }
        }

        /// <summary>
        /// Monitor Background Tasks
        /// </summary>
        private void MonitorAsync()
        {
            _appMonitor = new Thread(() => RunMonitor(MonitorApp)) { IsBackground = true, Name = "WMC application monitor" };
            _computerMonitor = new Thread(() => RunMonitor(MonitorComputer)) { IsBackground = true, Name = "WMC memory monitor" };
            _appMonitor.Start();
            _computerMonitor.Start();
        }

        /// <summary>
        /// Monitor Computer Resources
        /// </summary>
        private static void RunMonitor(Action action)
        {
            try { action(); }
            catch (Exception error) { Logger.Error(error); }
        }

        internal void SetWindowVisible(bool visible)
        {
            var value = visible ? 1 : 0;
            var previous = Interlocked.Exchange(ref _windowVisible, value);
            if (!visible || previous == value || _disposed != 0)
                return;

            // Refresh immediately when restoring from the notification area instead of waiting for the next poll.
            try
            {
                Memory sample;
                if (!_computerService.TryGetMemory(out sample))
                    return;

                Computer.Memory = sample;
                RaisePropertyChanged(() => Computer);
                RaisePropertyChanged(() => PhysicalMemoryHeader);
                RaisePropertyChanged(() => VirtualMemoryHeader);
                NotificationService.Update(sample, IsOptimizationRunning);
            }
            catch (Exception error) { Logger.Error(error); }
        }

        private void MonitorComputer()
        {
            do
            {
                try
                {
                    if (!IsBusy && _disposed == 0)
                    {
                        Memory sample;
                        if (!_computerService.TryGetMemory(out sample)) continue;
                        Computer.Memory = sample;
                        if (_windowVisible != 0)
                        {
                            RaisePropertyChanged(() => Computer);
                            RaisePropertyChanged(() => PhysicalMemoryHeader);
                            RaisePropertyChanged(() => VirtualMemoryHeader);
                        }
                        NotificationService.Update(sample, IsOptimizationRunning);
                    }
                }
                catch (Exception error) { Logger.Error(error); }
            }
            while (!_monitorToken.WaitHandle.WaitOne(_windowVisible != 0 ? VisibleMemoryPollMilliseconds : HiddenMemoryPollMilliseconds));
        }

        /// <summary>
        /// Called when [optimize progress is update].
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="step">The step.</param>
        private void OnOptimizeProgressUpdate(byte value, string step)
        {
            OptimizationProgressPercentage = (byte)Math.Min(100, value * 100 / Math.Max(1, (int)OptimizationProgressTotal));
            OptimizationProgressStep = step;
            OptimizationProgressValue = value;
        }

        /// <summary>
        /// Optimize
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="selection">The preset or manual regions captured when this request was accepted.</param>
        private void Optimize(Enums.Memory.Optimization.Reason reason, OptimizationSelection selection)
        {
            IsBusy = true;
            NotificationService.Update(Computer.Memory, true);
            lock (_priorityLock)
            {
                var priority = Settings.RunOnPriority;
                App.SetPriority(priority);
                _appliedRunOnPriority = priority;
            }
            Memory before;
            var hasBefore = _computerService.TryGetMemory(out before);
            var result = selection.Execute(_computerService, reason);
            LastOptimizationSucceeded = result.Succeeded;
            Memory after;
            var hasAfter = _computerService.TryGetMemory(out after);
            if (hasAfter) Computer.Memory = after;
            RaisePropertyChanged(() => Computer);
            RaisePropertyChanged(() => PhysicalMemoryHeader);
            RaisePropertyChanged(() => VirtualMemoryHeader);
            if (!Settings.ShowOptimizationNotifications) return;
            var physical = (hasBefore && hasAfter ? Math.Max(0, after.Physical.Free.Bytes - before.Physical.Free.Bytes) : 0).ToMemoryUnit();
            var virtualMemory = (hasBefore && hasAfter ? Math.Max(0, after.Virtual.Free.Bytes - before.Virtual.Free.Bytes) : 0).ToMemoryUnit();
            var heading = result.SuccessCount > 0 ? Localizer.String.MemoryOptimized : Localizer.String.Invalid;
            var message = Settings.ShowVirtualMemory
                ? string.Format(Localizer.Culture, "{1}{0}{0}{2}: {3}{0}{4}: {5:0.#} {6}{0}{7}: {8:0.#} {9}", Environment.NewLine, heading.ToUpper(Localizer.Culture), Localizer.String.Reason, reason.GetString(), Localizer.String.PhysicalMemory, physical.Key, physical.Value, Localizer.String.VirtualMemory, virtualMemory.Key, virtualMemory.Value)
                : string.Format(Localizer.Culture, "{1}{0}{0}{2}: {3}{0}{4}: {5:0.#} {6}", Environment.NewLine, heading.ToUpper(Localizer.Culture), Localizer.String.Reason, reason.GetString(), Localizer.String.PhysicalMemory, physical.Key, physical.Value);
            if (!hasBefore || !hasAfter)
                message = heading + Environment.NewLine + Localizer.String.MemorySampleUnavailable;
            if (result.HasFailures)
                message += Environment.NewLine + string.Join(Environment.NewLine, result.Areas.Where(area => !area.Success).Select(area => area.Name + ": " + area.Error));
            Notify(message, icon: result.HasFailures ? Enums.Icon.Notification.Error : Enums.Icon.Notification.None);
        }

        /// <summary>
        /// Optimize
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        private bool OptimizeAsync(Enums.Memory.Optimization.Reason reason)
        {
            lock (_lifecycleLock)
            {
                if (_disposed != 0 || !CanOptimize || Interlocked.CompareExchange(ref _optimizationGate, 1, 0) != 0) return false;

                _optimizationCompleted.Reset();
                var requestId = unchecked(++_optimizationRequestId);
                try
                {
                    IsOptimizationRunning = true;
                    LastOptimizationSucceeded = false;
                    var selection = OptimizationPolicy.Capture(Computer.OperatingSystem);
                    var areas = selection.Areas;
                    OptimizationProgressStep = Localizer.String.Optimize;
                    OptimizationProgressValue = 0;
                    OptimizationProgressPercentage = 0;
                    OptimizationProgressTotal = (byte)(new BitArray(new[] { (int)areas }).OfType<bool>().Count(value => value) + 1);

                    if (!ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { if (!_monitorToken.IsCancellationRequested) Optimize(reason, selection); }
                        catch (Exception error)
                        {
                            Logger.Error(error);
                            if (Settings.ShowOptimizationNotifications) Notify(error.GetMessage(), icon: Enums.Icon.Notification.Error);
                        }
                        finally
                        {
                            var completion = new OptimizationCompletedEventArgs(requestId, LastOptimizationSucceeded);
                            try
                            {
                                // A PropertyChanged listener may throw; each reset must still run.
                                try { IsOptimizationRunning = false; } catch (Exception error) { Logger.Error(error); }
                                try { IsBusy = false; } catch (Exception error) { Logger.Error(error); }
                                try { NotificationService.Update(Computer.Memory, false); } catch (Exception error) { Logger.Error(error); }
                            }
                            finally
                            {
                                lock (_lifecycleLock)
                                {
                                    Interlocked.Exchange(ref _optimizationGate, 0);
                                    _optimizationCompleted.Set();
                                }
                                DispatcherHelper.Post(() => PublishOptimizationCompleted(completion));
                            }
                        }
                    }))
                        throw new InvalidOperationException("The optimization worker could not be queued.");

                    return true;
                }
                catch (Exception error)
                {
                    Logger.Error(error);
                    try
                    {
                        try { IsOptimizationRunning = false; } catch (Exception cleanupError) { Logger.Error(cleanupError); }
                        try { IsBusy = false; } catch (Exception cleanupError) { Logger.Error(cleanupError); }
                        try { NotificationService.Update(Computer.Memory, false); } catch (Exception cleanupError) { Logger.Error(cleanupError); }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _optimizationGate, 0);
                    }

                    _optimizationCompleted.Set();

                    if (Settings.ShowOptimizationNotifications)
                    {
                        try { Notify(error.GetMessage(), icon: Enums.Icon.Notification.Error); }
                        catch (Exception notifyError) { Logger.Error(notifyError); }
                    }

                    return false;
                }
            }
        }

        private void PublishOptimizationCompleted(OptimizationCompletedEventArgs completion)
        {
            lock (_lifecycleLock)
            {
                if (_disposed != 0 || completion.RequestId != _optimizationRequestId) return;
                _publishingCompletion = true;
            }
            try
            {
                var handler = OnOptimizeCommandCompleted;
                if (handler != null) handler(this, completion);
            }
            finally
            {
                _publishingCompletion = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Registers the optimization hotkey.
        /// </summary>
        /// <param name="modifiers">The modifiers.</param>
        /// <param name="key">The key.</param>
        private void RegisterOptimizationHotkey(ModifierKeys modifiers, Key key)
        {
            UnregisterOptimizationHotkey();
            Settings.OptimizationKey = key;
            Settings.OptimizationModifiers = modifiers;
            IsOptimizationKeyValid = true;
            if (Settings.UseHotkey)
            {
                var hotKey = new Hotkey(modifiers, key);
                IsOptimizationKeyValid = _hotKeyService.Register(hotKey, () =>
                {
                    if (_disposed == 0 && Settings.UseHotkey) OptimizeAsync(Enums.Memory.Optimization.Reason.Manual);
                });
                if (IsOptimizationKeyValid) _registeredHotkey = hotKey;
                else if (!_isReiniziliating)
                {
                    var message = string.Format(Localizer.Culture, Localizer.String.HotkeyIsInUseByOperatingSystem, hotKey);
                    Logger.Warning(message);
                    NotificationService.Notify(message);
                }
            }
            Settings.Save();
            RaisePropertyChanged(() => OptimizationKey);
            RaisePropertyChanged(() => OptimizationModifiers);
        }

        /// <summary>
        /// Reinitializes app after system resume from hibernation.
        /// </summary>
        public void ReinitializeAfterHibernation()
        {
            DispatcherHelper.Invoke(() =>
            {
                if (_disposed != 0) return false;
                try
                {
                    _isReiniziliating = true;
                    if (UseHotkey) RegisterOptimizationHotkey(Settings.OptimizationModifiers, Settings.OptimizationKey);
                    if (UseHotkey && !IsOptimizationKeyValid) throw new InvalidOperationException("Could not restore the optimization hotkey.");
                    Computer.Memory = _computerService.Memory;
                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);
                    RaisePropertyChanged(string.Empty);
                    return true;
                }
                finally { _isReiniziliating = false; }
            });
        }

        /// <summary>
        /// Removes the process from exclusion list.
        /// </summary>
        /// <param name="process">The process.</param>
        private void RemoveProcessFromExclusionList(string process)
        {
            try
            {
                IsBusy = true;
                lock (Settings.SyncRoot)
                    if (Settings.ProcessExclusionList.Remove(process)) Settings.Save();
                RaisePropertyChanged(() => Processes);
                RaisePropertyChanged(() => ProcessExclusionList);
                DispatcherHelper.Post(() => { if (OnRemoveProcessFromExclusionListCommandCompleted != null) OnRemoveProcessFromExclusionListCommandCompleted(); });
            }
            finally { IsBusy = false; }
        }

        /// <summary>
        /// Resets settings to the default configuration.
        /// </summary>
        private void ResetSettingsToDefaultConfiguration()
        {
            lock (_lifecycleLock)
            {
                if (!CanResetSettings) return;
                _resettingSettings = true;
            }
            try
            {
                IsBusy = true;
                UnregisterOptimizationHotkey();
                ConfigurationReset.Apply(true);
                ThemeManager.Theme = Enums.Theme.Dark;
                _lastAutoOptimizationByInterval = _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
                RefreshConfigurationResources();
            }
            catch (Exception error)
            {
                if (Settings.UseHotkey)
                    try { RegisterOptimizationHotkey(Settings.OptimizationModifiers, Settings.OptimizationKey); }
                    catch (Exception hotkeyError) { Logger.Error(hotkeyError); }
                Logger.Error(error);
                try { RefreshConfigurationResources(); }
                catch (Exception refreshError) { Logger.Error(refreshError); }
                Notify(error.GetMessage(), icon: Enums.Icon.Notification.Error);
                RaisePropertyChanged(string.Empty);
            }
            finally
            {
                lock (_lifecycleLock) _resettingSettings = false;
                try { IsBusy = false; } catch (Exception error) { Logger.Error(error); }
                try { CommandManager.InvalidateRequerySuggested(); } catch (Exception error) { Logger.Error(error); }
            }
        }

        private void RefreshConfigurationResources()
        {
            RefreshFontSize();
            _trayIconItems = null;
            RefreshMemorySelection();
            NotificationService.Initialize();
            NotificationService.Update(Computer.Memory, IsOptimizationRunning);
            RaisePropertyChanged(string.Empty);
        }

        private void QueueSettingsSave()
        {
            if (_disposed != 0) return;

            var app = WpfApplication.Current;
            if (app == null || app.Dispatcher == null)
            {
                Settings.Save();
                return;
            }

            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke((Action)QueueSettingsSave);
                return;
            }

            if (_settingsSaveTimer == null)
            {
                _settingsSaveTimer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                _settingsSaveTimer.Tick += OnSettingsSaveTimerTick;
            }

            Interlocked.Exchange(ref _settingsSavePending, 1);
            _settingsSaveTimer.Stop();
            _settingsSaveTimer.Start();
        }

        private void OnSettingsSaveTimerTick(object sender, EventArgs e)
        {
            var timer = sender as DispatcherTimer;
            if (timer != null) timer.Stop();

            // If flush already took the pending flag, it saved; if this tick took it, save even during disposal.
            if (Interlocked.Exchange(ref _settingsSavePending, 0) != 0)
                Settings.Save();
        }

        private void FlushPendingSettingsSave()
        {
            var timer = _settingsSaveTimer;
            _settingsSaveTimer = null;
            if (timer != null)
            {
                timer.Stop();
                timer.Tick -= OnSettingsSaveTimerTick;
            }

            if (Interlocked.Exchange(ref _settingsSavePending, 0) != 0)
                Settings.Save();
        }

        private void OnSettingsSaveFailed(Exception error)
        {
            DispatcherHelper.Post(() =>
            {
                if (_disposed != 0) return;
                Notify(string.Format(Localizer.Culture, Localizer.String.ErrorSaveSettings, error.GetMessage()), icon: Enums.Icon.Notification.Error);
            });
        }

        /// <summary>
        /// Unregisters the optimization hotkey.
        /// </summary>
        private void UnregisterOptimizationHotkey()
        {
            if (_registeredHotkey != null)
            {
                if (!_hotKeyService.Unregister(_registeredHotkey))
                    throw new InvalidOperationException("Could not unregister the previous optimization hotkey.");
                _registeredHotkey = null;
            }
            IsOptimizationKeyValid = true;
        }

        #endregion
    }
}
