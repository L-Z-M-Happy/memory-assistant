using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Main Window
    /// </summary>
    /// <seealso cref="Window" />
    /// <seealso cref="System.Windows.Markup.IComponentConnector" />
    public partial class MainWindow : View
    {
        private readonly MainViewModel _viewModel;
        private int _compactAnimationVersion;
        private bool? _appliedCompactMode;

        /// <summary>
        /// Initializes a new instance of the <see cref="MainWindow" /> class.
        /// </summary>
        public MainWindow()
        {
            // Check if application is shutting down
            if (Application.Current != null && Application.Current.Dispatcher != null && Application.Current.Dispatcher.HasShutdownStarted)
                return;

            InitializeComponent();
            SourceInitialized += (sender, args) =>
            {
                var source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
                if (source != null) source.AddHook(OnRestoreMessage);
            };

            // Set initial focus and the starting compact/expanded layout once on load
            Loaded += (s, e) =>
            {
                SetFocusTo(Optimize);
                if (_viewModel != null)
                    ApplyCompactState(_viewModel.CompactMode, false);
            };

            IsVisibleChanged += OnWindowVisibleChanged;
            StateChanged += (sender, args) =>
            {
                if (_viewModel != null)
                    _viewModel.SetWindowVisible(IsVisible && WindowState != WindowState.Minimized);
            };

            _viewModel = DataContext as MainViewModel;

            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
                Closed += OnMainWindowClosed;
                _viewModel.OnAddProcessToExclusionListCommandCompleted += OnAddProcessToExclusionListCommandCompleted;
                _viewModel.OnLanguageChangeCompleted += Refresh;
                _viewModel.OnNavigateUriCommandCompleted += OnNavigateUriCommandCompleted;
                _viewModel.OnOptimizeCommandCompleted += OnOptimizeCommandCompleted;
                _viewModel.OnRemoveProcessFromExclusionListCommandCompleted += OnRemoveProcessFromExclusionListCommandCompleted;
            }

            // Slider
            var sliderPreviewMouseLeftButtonDownEvent = new MouseButtonEventHandler((sender, e) =>
                {
                    var slider = (Slider)sender;
                    var track = slider.Template.FindName("PART_Track", slider) as Track;

                    if (!slider.IsMoveToPointEnabled || track == null || track.Thumb == null || track.Thumb.IsMouseOver)
                        return;

                    track.Thumb.UpdateLayout();
                    track.Thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
                    {
                        RoutedEvent = MouseLeftButtonDownEvent,
                        Source = track.Thumb
                    });
                });

            AutoOptimizationIntervalSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            AutoOptimizationMemoryUsageSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            FontSizeSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
        }

        private void OnMainWindowClosed(object sender, EventArgs e)
        {
            _compactAnimationVersion++;
            BeginAnimation(HeightProperty, null);
            ExpandedScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ContentGrid.CacheMode = null;
            if (_viewModel == null)
                return;

            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.OnAddProcessToExclusionListCommandCompleted -= OnAddProcessToExclusionListCommandCompleted;
            _viewModel.OnLanguageChangeCompleted -= Refresh;
            _viewModel.OnNavigateUriCommandCompleted -= OnNavigateUriCommandCompleted;
            _viewModel.OnOptimizeCommandCompleted -= OnOptimizeCommandCompleted;
            _viewModel.OnRemoveProcessFromExclusionListCommandCompleted -= OnRemoveProcessFromExclusionListCommandCompleted;
        }

        private void OnRemoveProcessFromExclusionListCommandCompleted()
        {
            // The clicked remove button leaves the tree; wait until IsBusy is released and layout settles.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_viewModel == null || !IsLoaded) return;
                SetFocusTo(AddProcessButton);
                if (!AddProcessButton.IsKeyboardFocused) SetFocusTo(Processes);
                if (!Processes.IsKeyboardFocused) SetFocusTo(Optimize);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>
        /// Restores keyboard focus to the primary action after any show/restore path.
        /// </summary>
        internal void RestoreFocusToOptimize()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsLoaded || !IsVisible) return;
                SetFocusTo(Optimize, force: true);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_viewModel == null)
                return;

            if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != "CompactMode")
                return;

            // VM notifications may be raised by monitor/optimization threads; never touch WPF state there.
            DispatcherHelper.Post(() =>
            {
                if (_viewModel == null || !IsLoaded)
                    return;

                ApplyCompactState(_viewModel.CompactMode, true);
            });
        }

        private void ApplyCompactState(bool compact, bool animate)
        {
            if (!animate)
            {
                _compactAnimationVersion++;
                BeginAnimation(HeightProperty, null);
                ExpandedHost.BeginAnimation(OpacityProperty, null);
                ContentGrid.CacheMode = null;
                ClearValue(WidthProperty);
                ClearValue(HeightProperty);
                SizeToContent = SizeToContent.WidthAndHeight;
                ExpandedScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                ExpandedHost.Opacity = 1d;
                ExpandedHost.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                _appliedCompactMode = compact;
                return;
            }

            if (_appliedCompactMode == compact)
                return;

            _appliedCompactMode = compact;
            AnimateCompactState(compact);
        }

        private void AnimateCompactState(bool compact)
        {
            var version = ++_compactAnimationVersion;
            var startHeight = ActualHeight;
            var startWidth = ActualWidth;

            BeginAnimation(HeightProperty, null);
            ExpandedHost.BeginAnimation(OpacityProperty, null);
            // The height tween temporarily makes the viewport shorter than the content;
            // suppress the Auto scrollbar while animating so it does not flash on the right edge.
            ExpandedScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;

            // Manual sizing is only needed during the height tween; normal layout returns to SizeToContent.
            // Switch to manual before measuring, otherwise WPF may auto-fit the window before the animation starts.
            SizeToContent = SizeToContent.Manual;
            Width = startWidth;
            Height = startHeight;
            var targetHeight = MeasureCompactHeight(compact);
            ExpandedHost.Visibility = Visibility.Visible;
            ExpandedHost.Opacity = compact ? 1d : 0d;
            // Cache the dense form to a bitmap while the window height is tweened;
            // this keeps the resize animation responsive instead of re-laying out every row per frame.
            ContentGrid.CacheMode = new BitmapCache(1d);

            var heightAnimation = new DoubleAnimation(startHeight, targetHeight, TimeSpan.FromMilliseconds(compact ? 210 : 260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            heightAnimation.Completed += (s, e) =>
            {
                if (version != _compactAnimationVersion)
                    return;

                BeginAnimation(HeightProperty, null);
                ExpandedHost.BeginAnimation(OpacityProperty, null);
                ContentGrid.CacheMode = null;
                ExpandedHost.Opacity = 1d;
                ExpandedHost.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                ClearValue(WidthProperty);
                ClearValue(HeightProperty);
                SizeToContent = SizeToContent.WidthAndHeight;
                ExpandedScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            };

            var opacityAnimation = new DoubleAnimation(compact ? 1d : 0d, compact ? 0d : 1d, TimeSpan.FromMilliseconds(compact ? 120 : 180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };

            BeginAnimation(HeightProperty, heightAnimation);
            ExpandedHost.BeginAnimation(OpacityProperty, opacityAnimation);
        }

        private double MeasureCompactHeight(bool compact)
        {
            var previousVisibility = ExpandedHost.Visibility;
            ExpandedHost.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            var width = _viewModel != null ? _viewModel.WindowWidth : 372d;
            RootBorder.Measure(new Size(width, double.PositiveInfinity));
            var target = RootBorder.DesiredSize.Height;
            ExpandedHost.Visibility = previousVisibility;

            var maximum = MaxHeight;
            if (!double.IsNaN(maximum) && !double.IsInfinity(maximum) && target > maximum)
                target = maximum;
            return Math.Max(0d, target);
        }

        /// <summary>
        /// Closes the window to the notification area.
        /// </summary>
        private IntPtr OnRestoreMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if ((uint)message != App.RestoreWindowMessage) return IntPtr.Zero;
            Show();
            ShowInTaskbar = true;
            WindowState = WindowState.Normal;
            Activate();
            Focus();
            RestoreFocusToOptimize();
            handled = true;
            return IntPtr.Zero;
        }

        private void CloseToTheNotificationArea()
        {
            if (Visibility == Visibility.Visible)
            {
                Hide();
                ShowInTaskbar = false;
            }
        }

        /// <summary>
        /// Called when the add process to exclusion list command is completed.
        /// </summary>
        private void OnAddProcessToExclusionListCommandCompleted(string process)
        {
            // Exclusions are sorted, so reveal the new row after the collection has been laid out.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_viewModel == null || !IsLoaded || !IsVisible) return;

                var target = ProcessExclusionList.Items.Cast<object>()
                    .FirstOrDefault(item => string.Equals(item as string, process, StringComparison.OrdinalIgnoreCase));
                if (target != null)
                {
                    var container = ProcessExclusionList.ItemContainerGenerator.ContainerFromItem(target) as FrameworkElement;
                    if (container != null)
                    {
                        container.BringIntoView();
                        return;
                    }
                }

                ProcessExclusionScrollViewer.ScrollToEnd();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>
        /// Called when the close button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnCloseButtonClick(object sender, RoutedEventArgs e)
        {
            if (Settings.CloseToTheNotificationArea)
            {
                SetFocusTo(Optimize);

                CloseToTheNotificationArea();

                App.ReleaseMemory();
            }
            else
                App.Shutdown();
        }

        /// <summary>
        /// Called when a combo box is right-clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="MouseButtonEventArgs"/> instance containing the event data.</param>
        private void OnComboBoxMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the donate menu item is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnDonateMenuItemClick(object sender, RoutedEventArgs e)
        {
            var window = new DonationWindow(this);

            window.ShowDialog();

            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the help button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnHelpButtonClick(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var contextMenu = button.Resources["HelpContextMenu"] as ContextMenu;

            if (contextMenu != null)
            {
                contextMenu.IsOpen = true;
                contextMenu.Placement = PlacementMode.Bottom;
                contextMenu.PlacementTarget = button;
            }
        }

        /// <summary>
        /// Called when the help button receives a right mouse button down event.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="MouseButtonEventArgs"/> instance containing the event data.</param>
        private void OnHelpButtonPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            SetFocusTo(Optimize);
            e.Handled = true;
        }

        /// <summary>
        /// Called when the minimize button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnMinimizeButtonClick(object sender, RoutedEventArgs e)
        {
            SetFocusTo(Optimize);

            WindowState = WindowState.Minimized;
            Dispatcher.BeginInvoke(new Action(App.ReleaseMemory), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.LeftButton == MouseButtonState.Pressed && !e.Handled)
                DragMove();
        }

        /// <summary>
        /// Called when the navigate URI command is completed.
        /// </summary>
        private void OnNavigateUriCommandCompleted()
        {
            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the optimize command is completed.
        /// </summary>
        private void OnOptimizeCommandCompleted(object sender, OptimizationCompletedEventArgs completion)
        {
            if (Settings.CloseAfterOptimization && completion.Succeeded)
            {
                if (Settings.CloseToTheNotificationArea)
                {
                    SetFocusTo(Optimize, force: true);
                    CloseToTheNotificationArea();
                }
                else
                {
                    App.Shutdown();
                }
            }
            else
            {
                // Wait for the button to be enabled before trying to refocus it.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsLoaded || !IsVisible) return;
                    SetFocusTo(Optimize, force: true);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        /// <summary>
        /// Called when the processes dropdown is opened.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs"/> instance containing the event data.</param>
        private void OnProcessesDropDownOpened(object sender, EventArgs e)
        {
            _viewModel.RaisePropertyChanged(() => _viewModel.Processes);
        }

        /// <summary>
        /// Called when the reset settings to default configuration menu item is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnResetSettingsToDefaultConfigurationClick(object sender, RoutedEventArgs e)
        {
            var window = new MessageDialog(this, Localizer.String.ResetConfirmation, Enums.Dialog.Button.No, Enums.Dialog.Button.Yes);

            var result = window.ShowDialog();

            if (result == true && _viewModel.ResetSettingsToDefaultConfigurationCommand.CanExecute(null))
                _viewModel.ResetSettingsToDefaultConfigurationCommand.Execute(null);

            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the window visibility changes.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="DependencyPropertyChangedEventArgs"/> instance containing the event data.</param>
        private void OnWindowVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_viewModel != null)
                _viewModel.SetWindowVisible(IsVisible);

            foreach (var window in OwnedWindows.Cast<View>().Where(window => window != null && !window.IsDialog))
            {
                if (window.IsLoaded)
                {
                    if (IsVisible)
                        window.Visibility = Visibility.Visible;
                    else
                        window.Visibility = Visibility.Hidden;
                }
            }
        }

        /// <summary>
        /// Sets the focus to the specified element.
        /// </summary>
        /// <param name="element">The element to focus.</param>
        /// <param name="force">If set to <c>true</c>, forces focus even if already focused.</param>
        private void SetFocusTo(object element, bool force = false)
        {
            var uiElement = element as UIElement;
            var inputElement = element as IInputElement;

            if (uiElement == null || inputElement == null)
                return;

            if (!uiElement.IsEnabled || !uiElement.IsVisible || !uiElement.Focusable)
                return;

            if (!force && uiElement.IsFocused)
                return;

            if (force && uiElement.IsFocused)
            {
                // Move focus to the window itself to ensure button loses focus
                Focus();

                // Then re-focus the element after a brief delay to allow animation state to reset
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsLoaded || !IsVisible) return;
                    Keyboard.Focus(uiElement);
                    FocusManager.SetFocusedElement(this, inputElement);
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
            else
            {
                // Normal focus - immediate
                Keyboard.ClearFocus();
                Keyboard.Focus(uiElement);
                FocusManager.SetFocusedElement(this, inputElement);
            }
        }
    }
}
