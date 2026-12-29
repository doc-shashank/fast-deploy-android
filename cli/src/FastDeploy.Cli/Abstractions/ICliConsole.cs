namespace FastDeploy.Cli.Abstractions;

public interface ICliConsole
{
    TextWriter Out { get; }
    TextWriter Error { get; }
}

public sealed class SystemCliConsole : ICliConsole
{
    public TextWriter Out => Console.Out;
    public TextWriter Error => Console.Error;
}
