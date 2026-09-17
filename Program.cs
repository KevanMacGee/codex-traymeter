namespace CodexTraymeter;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, @"Local\CodexTraymeter", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        using var context = new TrayApplicationContext();
        Application.Run(context);
        instance.ReleaseMutex();
    }
}
