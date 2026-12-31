using System;
using System.Windows.Forms;

namespace CoVolt.Setup;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool uninstall = args.Length > 0 && args[0].Equals("--uninstall", StringComparison.OrdinalIgnoreCase);
        if (!uninstall && !RuntimeCheck.Ensure()) return;
        Application.Run(uninstall ? new UninstallForm() : new InstallForm());
    }
}
