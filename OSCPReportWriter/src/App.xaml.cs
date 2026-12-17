using System.Windows;

namespace OSCPReportWriter;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show("Unexpected error:\n\n" + ex.Exception.Message, "OSCP Report Writer",
                MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            // WPF's generated Main ignores Shutdown's code, so set the process exit code directly
            int code = SelfTest.Run(e.Args[1]);
            Environment.ExitCode = code;
            Shutdown(code);
            return;
        }

        var file = e.Args.FirstOrDefault(File.Exists);
        new MainWindow(file).Show();
    }
}
