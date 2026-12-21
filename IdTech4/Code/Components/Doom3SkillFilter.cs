namespace IdTech4;

/// <summary>
/// The map entities the game doesn't spawn at the host's skill (<see cref="Doom3Vitals.Skill"/>;
/// <see cref="Formats.PlayerItems.Inhibited"/>), taken away as the map starts on the host.
/// <para>
/// Every machine builds the whole map, as its built form is shared whatever the skill (the scene cache, and clients that don't
/// know the host's skill when they build it); the map marks which skills keep each entity out
/// (<see cref="Doom3Entity.InhibitedSkills"/>, <see cref="Doom3MapItem.InhibitedSkills"/>). On the host they go before the
/// map's scripts start, so scripts never see them, as in the game, where they're never spawned. Clients remove theirs from
/// the host's removal records (and those who join later never see them); a loose pickup is the host's network object,
/// which goes for clients as it goes. Entity numbers stay as the map file has them, as in the game (an entity kept out
/// leaves its number unused).
/// </para>
/// <para>
/// A load is filtered by the save's skill, which the save sets before this (the game's loadgame runs the same filter after
/// setting g_skill from the save, base gamex86.dll 0x1003e9dd, 0x1003ea1f).
/// </para>
/// </summary>
static class Doom3SkillFilter
{
	/// <summary>On the host, as a map's world starts (before its scripts).</summary>
	internal static void Apply( Doom3Entity world )
	{
		if ( !Doom3EntitySync.IsAuthority || world.Scene.IsEditor )
			return;
		int bit = 1 << Doom3Vitals.Skill;
		var parent = Doom3EntitySync.MapParentOf( world.GameObject );
		var sync = Doom3EntitySync.Get( world.Scene );
		foreach ( var entity in world.Scene.GetAllComponents<Doom3Entity>().Where( x => (x.InhibitedSkills & bit) != 0 && !x.IsSpawned ).ToArray() )
		{
			if ( !entity.IsValid() || entity.GameObject.IsDestroyed || Doom3EntitySync.MapParentOf( entity.GameObject ) != parent )
				continue;
			// A loose prop is the host's network object, which goes for clients as it goes.
			if ( !Doom3EntitySync.IsNetworked( entity.GameObject ) )
				sync?.Removed( entity );
			entity.GameObject.Enabled = false;
			entity.GameObject.Destroy();
		}
		foreach ( var item in world.Scene.GetAllComponents<Doom3MapItem>().Where( x => (x.InhibitedSkills & bit) != 0 ).ToArray() )
		{
			if ( !item.IsValid() || item.GameObject.IsDestroyed || Doom3EntitySync.MapParentOf( item.GameObject ) != parent )
				continue;
			item.GameObject.Enabled = false;
			item.GameObject.Destroy();
		}
	}
}
