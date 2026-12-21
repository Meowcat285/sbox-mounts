namespace IdTech4;

/// <summary>
/// Keeps Sandbox's clean-up from taking the map. Its CleanupSystem notes which objects are there once a scene has loaded, and
/// "clean up everything" removes what has come since, and makes again what's gone. A map that a MapInstance is given later
/// was never noted, so all of it would go, and pieces of the first map come back in its place. The same happens to what a map
/// makes as it starts (doors' triggers, the places around the start), on the first map too.
/// </summary>
/// <remarks>
/// So once a map has started, the clean-up notes everything anew, with its own public method, on every machine (a client's
/// takes away what only that client has). Players' things are kept out: what Sandbox spawns for a player has an
/// <c>Ownable</c>, and the clean-up skips an object that's flagged <see cref="GameObjectFlags.DontDestroyOnLoad"/>, which
/// they are only during that call. Nor can it make the map's objects again: a MapInstance's own objects aren't saved, so
/// all it could bring back of an entity that's gone would be what was under it, by itself (a light still shining, say).
/// </remarks>
static class Doom3Cleanup
{
	static readonly Sandbox.Diagnostics.ProfileScope Scope = new( "Doom3Cleanup.TakeIn" );

	/// <summary>
	/// Has the clean-up take a map that has started as the scene's own. False to try again later: it takes its own first
	/// note of a scene up to a tenth of a second after the scene's maps are in.
	/// </summary>
	internal static bool TakeIn( Doom3Entity world )
	{
		var scene = world.Scene;
		// Another game than Sandbox.
		if ( Doom3Checkpoints.SystemOf( scene, "Sandbox.CleanupSystem" ) is not { } system )
			return true;
		var type = TypeLibrary.GetType( system.GetType() );
		if ( type.GetProperty( "HasBaseline" )?.GetValue( system ) is not bool has || type.GetMethod( "CaptureBaseline" ) is not { } capture )
			return true;
		if ( !has || world.Components.Get<MapInstance>( FindMode.EverythingInAncestors ) is { IsLoaded: false } )
			return false;
		using var _ = Scope.Start();
		var changed = new List<(GameObject Object, GameObjectFlags Flags)>();
		void Flag( GameObject go, GameObjectFlags flag )
		{
			if ( go.Flags.Contains( flag ) )
				return;
			changed.Add( (go, go.Flags) );
			go.Flags |= flag;
		}
		if ( TypeLibrary.GetType( "Ownable" ) is { } ownable )
			foreach ( var component in scene.GetAllComponents( ownable.TargetType ) )
				Flag( component.GameObject, GameObjectFlags.DontDestroyOnLoad );
		// The engine's and the mount's helpers, which it never removes: the navmesh's links would come back beside newer ones.
		foreach ( var go in scene.Children )
			if ( go.Flags.Contains( GameObjectFlags.Hidden ) )
				Flag( go, GameObjectFlags.DontDestroyOnLoad );
		foreach ( var top in Doom3EntitySync.MapParentOf( world.GameObject )?.Children ?? [] )
			foreach ( var go in top.GetAllObjects( false ) )
				Flag( go, GameObjectFlags.NotSaved );
		try
		{
			// Whether it can make them again too, which only the host does.
			capture.Invoke( system, [Networking.IsHost || !Networking.IsActive] );
		}
		finally
		{
			for ( int i = changed.Count - 1; i >= 0; i-- )
				changed[i].Object.Flags = changed[i].Flags;
		}
		return true;
	}
}
