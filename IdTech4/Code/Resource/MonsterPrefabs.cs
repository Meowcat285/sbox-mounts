using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Builds the prefab of a monster, to be spawned anywhere: what a map makes of an entity of its class, which gets a number
/// and a name as it's spawned (<see cref="Doom3Spawner.NextOwnNumber"/>).
/// </summary>
/// <param name="className">Its entityDef.</param>
sealed class MonsterPrefabLoader( string className ) : ResourceLoader<IdTech4Mount>
{
	/// <summary>The script objects whose monsters do all that the game's do.</summary>
	static readonly HashSet<string> complete = new( StringComparer.OrdinalIgnoreCase )
	{
		"monster_zombie", "monster_zombie_morgue", "monster_zombie_bernie", "monster_zombie_security_pistol", "monster_zombie_sawyer",
		"monster_zombie_commando_tentacle", "monster_zombie_commando_cgun",
		"monster_demon_imp", "monster_demon_trite", "monster_demon_maggot", "monster_demon_wraith", "monster_demon_revenant",
		"monster_demon_pinky", "monster_demon_hellknight", "monster_demon_mancubus", "monster_demon_cherub", "monster_demon_archvile",
		"monster_flying_lostsoul", "monster_flying_cacodemon",
		"monster_demon_vulgar", "monster_demon_trite_jump", "monster_demon_d3xp_bruiser", "monster_flying_forgotten",
		// The guardian and the sabaoth can't be without the seekers and path corners of their maps.
		"monster_boss_vagary", "monster_boss_cyberdemon",
		// So can't Resurrection of Evil's helltime hunter (places to appear at), its invulnerability hunter (rods) nor the Maledict.
		"monster_hunter_berserk",
	};

	/// <summary>
	/// Whether an entityDef is a monster to be listed: not a scene's that can't turn, nor a turret, which can't either and
	/// hangs from a ceiling where nothing can destroy it, nor one whose mesh the game was sold without (<c>monster_zombie_zfem</c>, <c>monster_zombie_chainsaw</c>).
	/// </summary>
	internal static bool IsListed( IdTech4Mount game, EntityDecl entity ) => game.Decls is var decls
		&& entity.Name.StartsWith( "monster_", StringComparison.OrdinalIgnoreCase )
		&& Doom3Actor.IsActorClass( decls.ValueOf( entity, "spawnclass" ) )
		&& complete.Contains( decls.ValueOf( entity, "scriptobject" ) ?? "" )
		&& decls.ValueOf( entity, "turn_rate" ) != "0"
		// No map has it: the others are made from it, and it's a skeleton without a head.
		&& !entity.Name.Equals( "monster_zombie_base", StringComparison.OrdinalIgnoreCase )
		// One for scenes only, without the animations of a charge, a bite or pain.
		&& !entity.Name.Equals( "monster_flying_forgotten2", StringComparison.OrdinalIgnoreCase )
		// The same zombies again, which only have another skin for the screen of an x-ray machine.
		&& string.IsNullOrEmpty( decls.ValueOf( entity, "skin_xray" ) )
		&& decls.Models.GetValueOrDefault( (decls.ValueOf( entity, "model" ) ?? "").ToLowerInvariant() ) is { } model
		&& decls.Resolve( model ).Mesh is { } mesh && game.Files.Has( mesh );

	internal static string PathOf( string className ) => $"entities/monsters/{className.ToLowerInvariant()}.prefab";

	PrefabFile prefab;
	readonly List<Resource> kept = [];

	protected override object Load()
	{
		var title = MapBuilder.DisplayName( className );
		var entity = new MapEntity( new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase ) { ["classname"] = className } );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "Group", Host.Title );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var maker = MapBuilder.AtRunTime( Host, $"{Host.Ident}/{Path}", null, null, kept );
			if ( maker.BuildAtRunTime( entity, -1, title ) is not { } root )
				return null;
			root.Name = title;
			// The spawner puts it where the floor is.
			root.WorldTransform = global::Transform.Zero;
			root.Tags.Add( "removable" );
			root.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ).IsSpawned = true;
			root.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ).Stand( Host );
			MapBuilder.NetworkActor( root );
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		kept.Clear();
		base.Shutdown();
	}
}
