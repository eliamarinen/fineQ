using System;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

namespace FineQ.Windows.Views
{
    /// <summary>
    /// Borderless launch screen shown while App composes the engine and the main window.
    /// The window ignores keyboard and pointer input and refuses to close until App calls
    /// <see cref="AllowClose"/> after the minimum launch interval.
    /// </summary>
    public partial class LaunchScreen : Window
    {
        private bool _allowClose;

        public LaunchScreen()
        {
            InitializeComponent();
            VersionText.Text = "Version " + ResolveVersion();
            BuildText.Text = "Build " + ResolveBuild();
            Loaded += OnLoaded;
        }

        /// <summary>Releases the close guard and closes the launch screen.</summary>
        internal void AllowClose()
        {
            _allowClose = true;
            Close();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Activate();
            Focus();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!_allowClose)
            {
                e.Cancel = true;
            }
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            base.OnPreviewKeyDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            base.OnKeyDown(e);
        }

        protected override void OnPreviewKeyUp(KeyEventArgs e)
        {
            e.Handled = true;
            base.OnPreviewKeyUp(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            e.Handled = true;
            base.OnKeyUp(e);
        }

        protected override void OnPreviewTextInput(TextCompositionEventArgs e)
        {
            e.Handled = true;
            base.OnPreviewTextInput(e);
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            e.Handled = true;
            base.OnTextInput(e);
        }

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            base.OnPreviewMouseDown(e);
        }

        protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
        {
            e.Handled = true;
            base.OnPreviewMouseUp(e);
        }

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            e.Handled = true;
            base.OnPreviewMouseWheel(e);
        }

        private static string ResolveVersion()
        {
            try
            {
                var assembly = typeof(LaunchScreen).Assembly;
                var informational = assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion;

                if (!string.IsNullOrWhiteSpace(informational))
                {
                    var plus = informational.IndexOf('+');
                    if (plus >= 0)
                    {
                        informational = informational.Substring(0, plus);
                    }

                    return informational;
                }

                var version = assembly.GetName().Version;
                if (version is not null)
                {
                    return version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
                }
            }
            catch (Exception)
            {
                // Fall through to the default version.
            }

            return "0.1.0";
        }

        private static string ResolveBuild()
        {
            try
            {
                var version = typeof(LaunchScreen).Assembly.GetName().Version;
                if (version is not null)
                {
                    var build = version.Build > 0 ? version.Build : version.Revision;
                    if (build > 0)
                    {
                        return build.ToString();
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to the default build.
            }

            return "1";
        }
    }
}
