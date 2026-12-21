namespace IdTech4;

/// <summary>
/// Which of its map's entities a weapon or ammo lying loose in a map is, so that a save knows which have been taken (see
/// <see cref="Doom3SaveState"/>). It goes when a player takes it: what's dropped again is the player's, which Sandbox saves.
/// </summary>
/// <remarks>
/// Not a <see cref="Doom3Entity"/>, as those that are bound, hidden or made at run time have: a loose one is a network
/// object of the host's, which the engine moves and removes on clients, and <see cref="Doom3EntitySync"/> and scripts
/// don't know it. The number is the same on every machine, but only the host uses it.
/// </remarks>
[Title( "Doom 3 Map Item" ), Category( "Doom 3" ), Icon( "tag" )]
public sealed class Doom3MapItem : Component
{
	/// <summary>Its place in the <c>.map</c> file, as <see cref="Doom3Entity.Number"/>.</summary>
	[Property] public int Number { get; set; } = -1;

	/// <summary>The skills that keep it out of the map, as <see cref="Doom3Entity.InhibitedSkills"/>.</summary>
	[Property] public int InhibitedSkills { get; set; }
}
