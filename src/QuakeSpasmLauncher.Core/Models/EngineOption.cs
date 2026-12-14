namespace QuakeSpasmLauncher.Core.Models;

public sealed record EngineOption(string Name, string Path, bool IsWindowsExecutable, bool LooksVrCapable)
{
    public override string ToString() => Name;
}
