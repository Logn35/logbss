namespace HiveCalc.Core;

public sealed record ProgramIdentity(string DisplayName, string Executable, string Slug)
{
    public static ProgramIdentity Calculator { get; } = new(ProgramNames.DisplayName, ProgramNames.Executable, ProgramNames.Slug);

    public string TagPrefix => Slug + "-v";
}
