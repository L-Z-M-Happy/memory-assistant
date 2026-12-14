using System.Windows;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Donation Window
    /// </summary>
    public partial class DonationWindow : View
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="DonationWindow" /> class.
        /// </summary>
        /// <param name="owner">The owner.</param>
        /// <param name="showInTaskbar">if set to <c>true</c> [show in taskbar].</param>
        /// <param name="windowStartupLocation">The window startup location.</param>
        public DonationWindow(Window owner, bool showInTaskbar = false, WindowStartupLocation windowStartupLocation = WindowStartupLocation.CenterOwner)
            : base(owner, true)
        {
            InitializeComponent();
            LocalizeCloseToolTip(this);

            ShowInTaskbar = showInTaskbar;
            WindowStartupLocation = windowStartupLocation;
        }

        private void OnCloseButtonClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private static void LocalizeCloseToolTip(DependencyObject element)
        {
            var button = element as System.Windows.Controls.Button;
            if (button != null && (button.ToolTip as string) == "Close") button.ToolTip = Localizer.String.Close;
            foreach (var child in LogicalTreeHelper.GetChildren(element))
            {
                var dependency = child as DependencyObject;
                if (dependency != null) LocalizeCloseToolTip(dependency);
            }
        }
    }
}
