namespace IdTech4;

/// <summary>
/// What something a Doom 3 weapon hits is made of, as the game names it (none, metal, stone, flesh, wood, cardboard, liquid,
/// glass, plastic, ricochet: gamex86.dll's table at 0x101E2908), which picks a projectile's detonation particles and sounds
/// and a melee weapon's sound. This is the one place that maps the engine's surfaces to Doom 3's, on Doom 3's maps and on
/// any other.
/// </summary>
/// <remarks>
/// <para>
/// Doom 3's maps give their materials the engine's surfaces by what they're declared as (<see cref="Formats.SurfaceTypes"/>),
/// so those surfaces map back to the same type here. <c>ricochet</c> has no surface of its own: those materials keep the
/// metal surface (so the engine's own impact and footstep sounds stay metal's), and what they're on collides through
/// colliders tagged <see cref="RicochetTag"/>, which a map builds on every machine (MapLoader.AddRicochet). A trace that
/// hits one reads the tag from the hit shape (<see cref="TypeOf(in SceneTraceResult)"/>).
/// </para>
/// <para>
/// On other maps the engine's surfaces are mapped by <see cref="Types"/>, chosen for the mount since Doom 3 has nothing for
/// some of them; none ricochets (the user's choice, 2026-12-10). A surface that isn't listed (another package's) is
/// matched by words in its name, then by its base surface's, and if nothing matches it's taken to say nothing: none,
/// which the game treats as metal for effects and sounds.
/// </para>
/// </remarks>
static class Doom3Surfaces
{
	/// <summary>The tag of the colliders that a Doom 3 map builds for what's declared <c>ricochet</c>.</summary>
	public const string RicochetTag = "doom3_ricochet";

	/// <summary>
	/// The engine's surfaces by resource name (core's <c>surfaces/*.surface</c>, which the mount's Doom 3 surfaces are too),
	/// and the Doom 3 type each is taken as.
	/// </summary>
	static readonly Dictionary<string, string> Types = new( StringComparer.OrdinalIgnoreCase )
	{
		// What SurfaceTypes gives Doom 3's materials, back to what they were declared as
		["metal"] = "metal",
		["default"] = "stone",
		["flesh"] = "flesh",
		["wood"] = "wood",
		["cardboard"] = "cardboard",
		["water"] = "liquid",
		["glass"] = "glass",
		["plastic"] = "plastic",
		// The engine's other core surfaces, as matching by words in their names (else their base surface, default) takes
		// them: Doom 3 has nothing for fabric or wheels, so those are stone
		["metal.sheet"] = "metal",
		["wood.sheet"] = "wood",
		["plastic.sheet"] = "plastic",
		["ceramic"] = "stone",
		["dirt"] = "stone",
		["grass"] = "stone",
		["rubber"] = "plastic",
		["fabric"] = "stone",
		["slippy_wheels"] = "stone",
	};

	/// <summary>
	/// What a trace hit is made of: <c>ricochet</c> if the hit shape has <see cref="RicochetTag"/>, else by its surface
	/// (<see cref="TypeOf(Surface, GameObject)"/>).
	/// </summary>
	public static string TypeOf( in SceneTraceResult hit ) =>
		hit.Hit && hit.HasTag( RicochetTag ) ? "ricochet" : TypeOf( hit.Surface, hit.GameObject );

	/// <summary>The game's name for what a surface is made of, or null if it doesn't say (which weapons take to be metal).</summary>
	public static string TypeOf( Surface surface, GameObject hit )
	{
		for ( int depth = 0; surface is not null && depth < 8; depth++, surface = surface.GetBaseSurface() )
		{
			var name = surface.ResourceName?.ToLowerInvariant() ?? "";
			// The engine's default surface says nothing of what a character is made of (players' capsules have it): a thing
			// that bleeds is flesh, as an actor is in the game whose material doesn't say (SurfaceTypes.FromDeclared)
			if ( name is "default" && Bleeds( hit ) )
				return "flesh";
			if ( Types.TryGetValue( name, out var listed ) )
				return listed;
			if ( ByWords( name ) is { } type )
				return type;
		}
		// Characters that don't say are flesh, as they are in the game.
		return Bleeds( hit ) ? "flesh" : null;
	}

	/// <summary>A surface that isn't in <see cref="Types"/>, by words in its name.</summary>
	static string ByWords( string name ) => name switch
	{
		_ when name.Contains( "flesh" ) || name.Contains( "player" ) || name.Contains( "meat" ) => "flesh",
		_ when name.Contains( "metal" ) => "metal",
		_ when name.Contains( "wood" ) => "wood",
		_ when name.Contains( "glass" ) => "glass",
		_ when name.Contains( "plastic" ) || name.Contains( "rubber" ) => "plastic",
		_ when name.Contains( "cardboard" ) || name.Contains( "paper" ) => "cardboard",
		_ when name.Contains( "water" ) || name.Contains( "slime" ) => "liquid",
		_ when name.Contains( "concrete" ) || name.Contains( "stone" ) || name.Contains( "rock" ) || name.Contains( "brick" ) || name.Contains( "dirt" ) => "stone",
		_ => null,
	};

	/// <summary>Whether something bleeds (the game's <c>bleed</c>), which characters, things that can be hurt and aren't loose, are taken to do. A player's controller moves by a rigidbody of its own, which doesn't make it loose.</summary>
	public static bool Bleeds( GameObject hit ) =>
		hit?.GetComponentInParent<Component.IDamageable>() is not null and not Doom3Damageable
		&& (hit.GetComponentInParent<Rigidbody>() is null || hit.GetComponentInParent<PlayerController>() is not null);

	/// <summary>
	/// The box around what an object's ricochet children (<see cref="RicochetTag"/>) collide with, in the object's own space,
	/// or null if it has none: that part of its collision isn't on its own collider.
	/// </summary>
	public static BBox? RicochetBounds( GameObject go )
	{
		BBox? bounds = null;
		foreach ( var child in go.Children )
		{
			if ( !child.Tags.Has( RicochetTag ) || child.Components.Get<ModelCollider>() is not { Model.Physics: not null } collider )
				continue;
			var box = collider.Model.PhysicsBounds.Transform( child.LocalTransform );
			bounds = bounds is { } b ? b.AddBBox( box ) : box;
		}
		return bounds;
	}
}
