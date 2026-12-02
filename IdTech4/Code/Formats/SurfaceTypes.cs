namespace IdTech4.Formats;

/// <summary>
/// What a material is made of, by the names of the engine's surfaces, which give footsteps, impact sounds and effects.
/// </summary>
/// <remarks>
/// As the game does it (in gamex86.dll): a material's type is the keyword it's declared with, or "none". Footsteps
/// look for <c>snd_footstep_&lt;type&gt;</c> before <c>snd_footstep</c>. Projectiles look for <c>snd_&lt;type&gt;</c>, then
/// <c>snd_metal</c>, then <c>snd_impact</c>, and take metal when nothing was hit. Damage to an animated entity that's
/// "none" asks the entity, which is flesh for actors (characters, monsters and the player) and metal for the rest. So
/// whatever doesn't say is metal, unless it's an actor.
/// </remarks>
public static class SurfaceTypes
{
	/// <summary>What surfaces are made of, as the game names them.</summary>
	public static readonly IReadOnlySet<string> Declared = new HashSet<string> { "metal", "stone", "flesh", "wood", "cardboard", "liquid", "glass", "plastic", "ricochet" };

	/// <summary>The name of the engine's surface for a material.</summary>
	/// <param name="isActor">Whether it's on a character, monster or player, which is flesh unless it says otherwise.</param>
	public static string For( MaterialDecl decl, bool isActor = false ) => FromDeclared( decl?.SurfaceType, isActor );

	/// <summary>The engine's surface for what the game says a material is made of, or null if it doesn't say.</summary>
	public static string FromDeclared( string type, bool isActor = false ) => type switch
	{
		"metal" or "ricochet" => "metal",
		// The engine's default steps and sounds like concrete.
		"stone" => "default",
		"flesh" => "flesh",
		"wood" => "wood",
		"cardboard" => "cardboard",
		"liquid" => "water",
		"glass" => "glass",
		"plastic" => "plastic",
		_ => isActor ? "flesh" : "metal"
	};
}
