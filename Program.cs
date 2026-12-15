namespace LoginLineup;

internal static class Program
{
    internal static Icon WindowIcon { get; } = new(typeof(Program), "LoginLineup.ico");

    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is [var benchmarkArgument] && benchmarkArgument.Equals(SignInLists.BenchmarkArgument, StringComparison.OrdinalIgnoreCase))
        {
            if (SignInLists.RunBenchmark())
            {
                Application.Run(new Form1());
            }

            return;
        }

        if (args is [var argument] &&
            (argument.Equals(SignInLists.Argument, StringComparison.OrdinalIgnoreCase) ||
            argument.Equals(SignInLists.LegacyArgument, StringComparison.OrdinalIgnoreCase)))
        {
            SignInLists.Run();
            return;
        }

        Application.Run(new Form1());
    }
}
