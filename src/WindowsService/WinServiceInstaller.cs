using System;
using System.Collections;
using System.ComponentModel;
using System.Configuration.Install;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Windows Memory Cleaner Service Installer
    /// </summary>
    [RunInstaller(true)]
    public class WinServiceInstaller : Installer
    {
        private readonly ServiceInstaller _serviceInstaller;
        private readonly ServiceProcessInstaller _processInstaller;

        /// <summary>
        /// Initializes a new instance of the <see cref="WinServiceInstaller" /> class.
        /// </summary>
        public WinServiceInstaller()
        {
            _processInstaller = new ServiceProcessInstaller
            {
                Account = ServiceAccount.LocalSystem
            };

            _serviceInstaller = new ServiceInstaller
            {
                DelayedAutoStart = Environment.OSVersion.Version.Major >= 6,
                Description = Constants.App.Repository.Uri.ToString(),
                DisplayName = Constants.App.DisplayName,
                ServiceName = Constants.App.Name,
                StartType = ServiceStartMode.Automatic
            };

            Installers.Add(_processInstaller);
            Installers.Add(_serviceInstaller);
        }

        /// <summary>
        /// Installs the service
        /// </summary>
        public static void Install()
        {
            var source = Assembly.GetExecutingAssembly().Location;
            ProtectedExecutable.Verify(source);

            Uninstall();

            var executable = ServiceDeployment.Deploy(source);

            ManagedInstallerClass.InstallHelper(new[]
            {
                "/LogToConsole=true",
                executable
            });
        }

        /// <summary>
        /// Raises the <see cref="E:System.Configuration.Install.Installer.AfterInstall" /> event.
        /// </summary>
        /// <param name="savedState">An <see cref="T:System.Collections.IDictionary" /> that contains the state of the computer after all the installers contained in the <see cref="P:System.Configuration.Install.Installer.Installers" /> property have completed their installations.</param>
        protected override void OnAfterInstall(IDictionary savedState)
        {
            base.OnAfterInstall(savedState);

            ConfigureServiceSettings();

            // Start service after install
            using (var sc = new ServiceController(_serviceInstaller.ServiceName))
                sc.Start();
        }

        internal static void ConfigureServiceSettings()
        {
            var previousStartup = Settings.RunOnStartup;
            var previousShortcut = Settings.CreateStartMenuShortcut;
            try
            {
                if (!DesktopIntegration.Current.SetStartup(false))
                    throw new InvalidOperationException(Localizer.String.ErrorStartupTask);
                // Zero means the user disabled this trigger; installing the service must preserve that choice.
                Settings.RunOnPriority = Enums.Priority.Low;
                Settings.RunOnStartup = false;
                Settings.ShowOptimizationNotifications = false;
                Settings.SaveOrThrow();
            }
            catch (Exception failure)
            {
                var recovery = ConfigurationReset.RecoverDesktop(previousStartup, previousShortcut, false);
                if (recovery.Count != 0)
                {
                    recovery.Insert(0, failure);
                    throw new AggregateException("Service configuration and recovery did not complete.", recovery);
                }
                throw;
            }
        }

        /// <summary>
        /// Raises the <see cref="E:System.Configuration.Install.Installer.BeforeInstall" /> event.
        /// </summary>
        /// <param name="savedState">An <see cref="T:System.Collections.IDictionary" /> that contains the state of the computer before the installers in the <see cref="P:System.Configuration.Install.Installer.Installers" /> property are installed. This <see cref="T:System.Collections.IDictionary" /> object should be empty at this point.</param>
        protected override void OnBeforeInstall(IDictionary savedState)
        {
            Context.Parameters["assemblypath"] = CommandLine.Quote(Context.Parameters["assemblypath"]) + " /Service";

            base.OnBeforeInstall(savedState);
        }

        /// <summary>
        /// Raises the <see cref="E:System.Configuration.Install.Installer.BeforeUninstall" /> event.
        /// </summary>
        /// <param name="savedState">An <see cref="T:System.Collections.IDictionary" /> that contains the state of the computer before the installers in the <see cref="P:System.Configuration.Install.Installer.Installers" /> property uninstall their installations.</param>
        protected override void OnBeforeUninstall(IDictionary savedState)
        {
            Context.Parameters["assemblypath"] = "\"" + Context.Parameters["assemblypath"] + "\" /Service";

            base.OnBeforeUninstall(savedState);
        }

        /// <summary>
        /// Uninstalls the service
        /// </summary>
        public static void Uninstall()
        {
            if (!WinService.IsInstalled) return;

            var executable = Assembly.GetExecutingAssembly().Location;
            ProtectedExecutable.Verify(executable);

            using (var service = new ServiceController(Constants.App.Name))
            {
                if (service.Status != ServiceControllerStatus.Stopped)
                {
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                }
            }
            ManagedInstallerClass.InstallHelper(new[]
            {
                "/Uninstall", "/LogToConsole=true", executable
            });
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (WinService.IsInstalled)
            {
                if (DateTime.UtcNow >= deadline) throw new System.TimeoutException("The service is still pending deletion. Close its management window and retry.");
                Thread.Sleep(200);
            }
        }
    }
}
