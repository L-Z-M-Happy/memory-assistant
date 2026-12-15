using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Threading;
using Cursors = System.Windows.Input.Cursors;
using WpfApplication = System.Windows.Application;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Notification Service
    /// </summary>
    public class NotificationService : INotificationService
    {
        #region Fields

        private int _currentRotationAngle;
        private Icon _currentIcon;
        private volatile bool _disposed;
        private int _disposePosted;
        private string _lastText;
        private readonly Icon _imageIcon;
        private Icon _memoryIcon;
        private int _memoryIconPercentage = -1;
        private readonly NotifyIcon _notifyIcon;
        private readonly object _disposeLock = new object();
        private Icon[] _rotationIcons = new Icon[12];
        private int _rotationPercentage = -1;
        private DispatcherTimer _rotationTimer;
        private readonly Action<int, string, string, ToolTipIcon> _showBalloon;

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes a new instance of the <see cref="NotificationService" /> class.
        /// </summary>
        /// <param name="notifyIcon">Notify Icon</param>
        public NotificationService(NotifyIcon notifyIcon)
            : this(notifyIcon, null) { }

        internal NotificationService(NotifyIcon notifyIcon, Action<int, string, string, ToolTipIcon> showBalloon)
        {
            _currentRotationAngle = 0;
            _imageIcon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            _notifyIcon = notifyIcon;
            _showBalloon = showBalloon ?? ((timeout, title, message, icon) => _notifyIcon.ShowBalloonTip(timeout, title, message, icon));

            Initialize();
        }

        /// <summary>
        /// Initializes the notification service
        /// </summary>
        public void Initialize()
        {
            var app = WpfApplication.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                DispatcherHelper.Post(Initialize);
                return;
            }
            if (_disposed || _notifyIcon == null)
                return;

            // Notification Areas (Menu)
            var previousMenu = _notifyIcon.ContextMenuStrip;
            _notifyIcon.ContextMenuStrip = new TrayIconContextMenuControl();
            if (previousMenu != null) previousMenu.Dispose();

            // Open the main window from the tray even when it was started hidden.
            _notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.Settings, null, (sender, args) =>
            {
                var current = WpfApplication.Current;
                var window = current == null ? null : current.MainWindow;
                if (window == null) return;
                if (window.Visibility != System.Windows.Visibility.Visible) window.Show();
                window.ShowInTaskbar = true;
                window.WindowState = System.Windows.WindowState.Normal;
                window.SetCurrentValue(System.Windows.Window.TopmostProperty, true);
                window.SetCurrentValue(System.Windows.Window.TopmostProperty, Settings.AlwaysOnTop);
                window.Activate();
                window.Focus();
            });

            _notifyIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());

            // Optimize
            _notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.Optimize, null, (sender, args) =>
            {
                var mainViewModel = DependencyInjection.Container.Resolve<MainViewModel>();

                if (mainViewModel.OptimizeCommand.CanExecute(null))
                    mainViewModel.OptimizeCommand.Execute(null);
            });

            _notifyIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());

            // Exit
            _notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.Exit, null, (sender, args) =>
            {
                App.Shutdown();
            });

            Update(new Memory());

            _notifyIcon.Visible = true;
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
            if (!disposing)
                return;

            var app = WpfApplication.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                if (System.Threading.Interlocked.Exchange(ref _disposePosted, 1) != 0)
                    return;

                if (!DispatcherHelper.Post(() =>
                {
                    System.Threading.Interlocked.Exchange(ref _disposePosted, 0);
                    Dispose(true);
                }))
                {
                    // The dispatcher is shutting down; release native resources synchronously.
                    System.Threading.Interlocked.Exchange(ref _disposePosted, 0);
                    DisposeCore();
                }
                return;
            }

            DisposeCore();
        }

        private void DisposeCore()
        {
            {
                lock (_disposeLock)
                {
                    if (_disposed)
                        return;

                    _disposed = true;
                }

                try
                {
                    if (_rotationTimer != null)
                    {
                        _rotationTimer.Stop();
                        _rotationTimer.Tick -= OnRotationTimerTick;
                        _rotationTimer = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                ContextMenuStrip menu = null;
                try
                {
                    if (_notifyIcon != null)
                    {
                        menu = _notifyIcon.ContextMenuStrip;
                        _notifyIcon.ContextMenuStrip = null;
                        _notifyIcon.Visible = false;
                        _notifyIcon.Icon = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (_currentIcon != null && _currentIcon != _imageIcon && _currentIcon != _memoryIcon && !IsCachedRotationIcon(_currentIcon))
                    {
                        _currentIcon.Dispose();
                        _currentIcon = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    foreach (var icon in _rotationIcons)
                        if (icon != null) icon.Dispose();
                    if (_memoryIcon != null)
                    {
                        _memoryIcon.Dispose();
                        _memoryIcon = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (_imageIcon != null)
                        _imageIcon.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (_notifyIcon != null)
                        _notifyIcon.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (menu != null)
                        menu.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }
        }

        #endregion

        #region Methods

        /// <summary>
        /// Cleans up the rotation timer resources and resets the rotation angle
        /// </summary>
        private void CleanupRotationTimer()
        {
            try
            {
                _currentRotationAngle = 0;

                if (_rotationTimer != null)
                {
                    _rotationTimer.Stop();
                    _rotationTimer.Tick -= OnRotationTimerTick;
                    _rotationTimer = null;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        /// <summary>
        /// Gets the appropriate tray icon based on settings and current state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>The tray icon to display</returns>
        private Icon GetIcon(Memory memory, bool isOptimizing)
        {
            try
            {
                // The notification area has its own circular memory readout, independent of the app artwork.
                if (isOptimizing)
                {
                    EnsureActivityIcons(memory.Physical.Used.Percentage);
                    StartRotationAnimation();
                    return _rotationIcons[(_currentRotationAngle / 30) % _rotationIcons.Length] ?? _imageIcon;
                }

                StopRotationAnimation();
                return GetMemoryRingIcon(memory);
            }
            catch
            {
                return _imageIcon;
            }
        }

        private void EnsureActivityIcons(int percentage)
        {
            percentage = Math.Max(0, Math.Min(100, percentage));
            if (_rotationPercentage == percentage && _rotationIcons[0] != null)
                return;

            var icons = new Icon[_rotationIcons.Length];
            for (var frame = 0; frame < icons.Length; frame++)
            {
                var rendered = CreateMemoryRingIcon(percentage, frame);
                if (rendered != null && !ReferenceEquals(rendered, _imageIcon))
                    icons[frame] = rendered;
            }

            var previous = _rotationIcons;
            _rotationIcons = icons;
            _rotationPercentage = percentage;
            foreach (var icon in previous)
                if (icon != null && icon != _currentIcon && !ReferenceEquals(icon, _imageIcon))
                    icon.Dispose();
        }

        private bool IsCachedRotationIcon(Icon icon)
        {
            if (icon == null)
                return false;
            foreach (var rotationIcon in _rotationIcons)
                if (rotationIcon == icon) return true;
            return false;
        }

        /// <summary>
        /// Draws the notification-area ring: cool blue track, cyan progress and the used percentage.
        /// </summary>
        private Icon GetMemoryRingIcon(Memory memory)
        {
            var percentage = Math.Max(0, Math.Min(100, memory.Physical.Used.Percentage));
            if (_memoryIcon != null && _memoryIconPercentage == percentage)
                return _memoryIcon;

            try
            {
                var rendered = CreateMemoryRingIcon(percentage, -1);
                // A failed render returns the shared fallback icon. Never cache or dispose it.
                if (rendered == null || ReferenceEquals(rendered, _imageIcon))
                    return rendered ?? _imageIcon;

                // Update owns the swap: it disposes the previous current icon only
                // after NotifyIcon.Icon points at the replacement.
                _memoryIcon = rendered;
                _memoryIconPercentage = percentage;
                return _memoryIcon;
            }
            catch
            {
                return _imageIcon;
            }
        }

        /// <summary>
        /// Renders the notification-area readout as a high-contrast rounded tile.
        /// A negative frame draws the actual used percentage; a 0..11 frame rotates the activity arc.
        /// The central number omits the percent sign so two or three digits stay legible at 16 px.
        /// </summary>
        private Icon CreateMemoryRingIcon(int percentage, int activityFrame)
        {
            try
            {
                using (var image = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                using (var graphics = Graphics.FromImage(image))
                using (var tile = RoundedRectangle(new RectangleF(0.5f, 0.5f, 31f, 31f), 7.5f))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.CompositingQuality = CompositingQuality.HighQuality;

                    using (var tileBrush = new LinearGradientBrush(new RectangleF(0, 0, 32, 32),
                        Color.FromArgb(255, 21, 53, 86), Color.FromArgb(255, 8, 20, 39), 105f))
                        graphics.FillPath(tileBrush, tile);
                    using (var rim = new Pen(Color.FromArgb(210, 79, 132, 177), 0.9f))
                        graphics.DrawPath(rim, tile);

                    // A faint inner well keeps the central digits detached from the progress ring.
                    using (var well = new SolidBrush(Color.FromArgb(255, 10, 25, 45)))
                        graphics.FillEllipse(well, 3.5f, 3.5f, 25f, 25f);

                    using (var trackPen = new Pen(Color.FromArgb(230, 55, 103, 150), 2.7f))
                    {
                        trackPen.StartCap = LineCap.Round;
                        trackPen.EndCap = LineCap.Round;
                        graphics.DrawEllipse(trackPen, 2.45f, 2.45f, 27.1f, 27.1f);
                    }

                    if (activityFrame >= 0)
                    {
                        // Rotating cyan-to-blue arc, while the percentage stays fixed at the center.
                        var startAngle = -90f + (activityFrame % 12) * 30f;
                        using (var activityBrush = new LinearGradientBrush(new RectangleF(2, 2, 28, 28),
                            Color.FromArgb(255, 97, 250, 235), Color.FromArgb(255, 145, 198, 255), 48f))
                        using (var activityPen = new Pen(activityBrush, 2.9f))
                        {
                            activityPen.StartCap = LineCap.Round;
                            activityPen.EndCap = LineCap.Round;
                            graphics.DrawArc(activityPen, 2.45f, 2.45f, 27.1f, 27.1f, startAngle, 232f);
                        }
                    }
                    else if (percentage > 0)
                    {
                        using (var progressBrush = new LinearGradientBrush(new RectangleF(2, 2, 28, 28),
                            Color.FromArgb(255, 101, 250, 235), Color.FromArgb(255, 142, 194, 255), 48f))
                        using (var progressPen = new Pen(progressBrush, 2.7f))
                        {
                            progressPen.StartCap = LineCap.Round;
                            progressPen.EndCap = LineCap.Round;
                            graphics.DrawArc(progressPen, 2.45f, 2.45f, 27.1f, 27.1f, -90f, percentage * 3.6f);
                        }
                    }

                    using (var textBrush = new SolidBrush(Color.FromArgb(255, 249, 253, 255)))
                    using (var font = new Font("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var label = new GraphicsPath())
                    using (var format = StringFormat.GenericTypographic)
                    {
                        var text = percentage.ToString(CultureInfo.InvariantCulture);
                        label.AddString(text, font.FontFamily, (int)FontStyle.Bold, font.Size, new PointF(0, 0), format);
                        var bounds = label.GetBounds();
                        var targetWidth = text.Length >= 3 ? 21.5f : 22.2f;
                        var targetHeight = text.Length >= 3 ? 15.2f : 17.4f;
                        var factor = Math.Min(targetWidth / bounds.Width, targetHeight / bounds.Height);
                        using (var matrix = new Matrix(factor, 0f, 0f, factor,
                            16f - (bounds.Left + bounds.Width / 2f) * factor,
                            16.25f - (bounds.Top + bounds.Height / 2f) * factor))
                            label.Transform(matrix);
                        graphics.FillPath(textBrush, label);
                    }

                    var handle = image.GetHicon();
                    try
                    {
                        using (var icon = Icon.FromHandle(handle))
                            return (Icon)icon.Clone();
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(handle);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
                return _imageIcon;
            }
        }

        private static GraphicsPath RoundedRectangle(RectangleF rectangle, float radius)
        {
            var path = new GraphicsPath();
            var diameter = radius * 2f;
            path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180f, 90f);
            path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270f, 90f);
            path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0f, 90f);
            path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Gets the tray icon tooltip text based on memory usage and optimization state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>The formatted tooltip text</returns>
        private string GetText(Memory memory, bool isOptimizing)
        {
            try
            {
                string text;

                if (isOptimizing)
                    text = Localizer.String.Optimizing.ToUpper(Localizer.Culture);
                else
                {
                    text = Settings.ShowVirtualMemory
                        ? string.Format(Localizer.Culture, "{0}: {1}%{2}{3}: {4}%", Localizer.String.PhysicalMemory, memory.Physical.Used.Percentage, Environment.NewLine, Localizer.String.VirtualMemory, memory.Virtual.Used.Percentage)
                        : string.Format(Localizer.Culture, "{0}: {1}%", Localizer.String.PhysicalMemory, memory.Physical.Used.Percentage);
                }
                
                // Truncate to 63 characters
                if (text.Length > 63)
                    text = text.Substring(0, 63);

                return text;
            }
            catch
            {
                return Constants.App.DisplayName;
            }
        }

        /// <summary>
        /// Shows or hides the loading cursor and enables/disables the context menu
        /// </summary>
        /// <param name="running">if set to <c>true</c> shows loading cursor and disables menu</param>
        public void Loading(bool running)
        {
            if (WpfApplication.Current == null || WpfApplication.Current.Dispatcher == null)
                return;

            // Multi-threading trick
            DispatcherHelper.Post(delegate
            {
                if (_disposed || _notifyIcon == null)
                    return;

                Mouse.OverrideCursor = running ? Cursors.Wait : null;

                if (_notifyIcon.ContextMenuStrip != null)
                    _notifyIcon.ContextMenuStrip.Enabled = !running;
            });
        }

        /// <summary>
        /// Displays a balloon tip notification from the system tray
        /// /// </summary>
        /// <param name="message">The notification message text</param>
        /// <param name="title">The notification title</param>
        /// <param name="timeout">The time period in seconds to display the notification</param>
        /// <param name="icon">The notification icon type</param>
        public void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None)
        {
            var app = WpfApplication.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                DispatcherHelper.Post(() => Notify(message, title, timeout, icon));
                return;
            }
            if (_disposed || _notifyIcon == null)
                return;

            try
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Visible = true;

                _showBalloon(timeout * 1000, title, message, (ToolTipIcon)icon);
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        /// <summary>
        /// Handles the rotation timer tick event to animate the icon rotation
        /// </summary>
        /// <param name="sender">The event sender</param>
        /// <param name="e">The event arguments</param>
        private void OnRotationTimerTick(object sender, EventArgs e)
        {
            lock (_disposeLock)
            {
                if (_disposed)
                    return;

                try
                {
                    // 12 pre-rendered 30-degree steps keep the spinner smooth without per-frame bitmap work.
                    _currentRotationAngle = (_currentRotationAngle + 30) % 360;

                    var newIcon = _rotationIcons[(_currentRotationAngle / 30) % _rotationIcons.Length] ?? _imageIcon;

                    _notifyIcon.Icon = newIcon;
                    _currentIcon = newIcon;
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed, ignore
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }
        }

        /// <summary>
        /// Starts the icon rotation animation for the optimization state
        /// </summary>
        private void StartRotationAnimation()
        {
            if (_rotationTimer != null || _disposed || WpfApplication.Current == null) return;
            _currentRotationAngle = 0;
            _rotationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _rotationTimer.Tick += OnRotationTimerTick;
            _rotationTimer.Start();
        }

        /// <summary>
        /// Stops the icon rotation animation
        /// </summary>
        private void StopRotationAnimation()
        {
            CleanupRotationTimer();
        }

        /// <summary>
        /// Updates the tray icon and tooltip text based on current memory usage and optimization state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <exception cref="ArgumentNullException">memory</exception>
        public void Update(Memory memory, bool isOptimizing = false)
        {
            if (memory == null)
                throw new ArgumentNullException("memory");

            var app = WpfApplication.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                DispatcherHelper.Post(() => Update(memory, isOptimizing));
                return;
            }

            lock (_disposeLock)
            {
                if (_disposed || _notifyIcon == null)
                    return;

                try
                {
                    var text = GetText(memory, isOptimizing);
                    if (!string.Equals(_lastText, text, StringComparison.Ordinal))
                    {
                        _notifyIcon.Text = text;
                        _lastText = text;
                    }

                    var newIcon = GetIcon(memory, isOptimizing);
                    if (!ReferenceEquals(_currentIcon, newIcon))
                    {
                        var oldIcon = _currentIcon;

                        _notifyIcon.Icon = newIcon;
                        _currentIcon = newIcon;

                        if (oldIcon != null && oldIcon != _imageIcon && oldIcon != _memoryIcon && oldIcon != newIcon && !IsCachedRotationIcon(oldIcon))
                        {
                            try
                            {
                                oldIcon.Dispose();
                            }
                            catch
                            {
                                // ignored
                            }
                        }
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed, ignore
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }
        }

        #endregion
    }
}
