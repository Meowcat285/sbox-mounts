namespace IdTech4;

/// <summary>
/// Doom 3, as it was first released. Resurrection of Evil is another mount (<see cref="ResurrectionOfEvilMount"/>).
/// </summary>
public sealed class Doom3Mount : IdTech4Mount
{
	public override string Ident => "doom3";
	public override string Title => "DOOM 3";
	protected override long AppId => 9050;
	protected override IReadOnlyList<string> Folders => ["base"];
}
