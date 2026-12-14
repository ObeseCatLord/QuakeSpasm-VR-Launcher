namespace QuakeSpasmLauncher.Core.Models;

public sealed record GameMod(string Name, string Path, bool IsVanilla, bool IsLink)
{
    public override string ToString() => IsVanilla ? "Quake / id1" : Name;
}
