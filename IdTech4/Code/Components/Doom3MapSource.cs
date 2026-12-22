using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// Brings a Doom 3 map in when the scene it's opened by (<see cref="MapSceneLoader"/>) is loaded by a MapInstance rather
/// than opened itself: the engine leaves out that scene's own MapInstance then, as one doesn't load another. The map's
/// objects are made as the MapInstance would make them, as its own children, so it takes them away with its map.
/// In the scene opened by itself this does nothing.
/// </summary>
/// <remarks>
/// It's done while the MapInstance loads, not by giving it the map's own path: it only looks at a changed path once the
/// scene runs, so players would spawn with no map under them, and a save's MapInstance has to keep the path it was saved with.
/// </remarks>
[Title( "Doom 3 Map Source" ), Category( "Doom 3" ), Icon( "map" )]
public sealed class Doom3MapSource : Component
{
	/// <summary>The scene that holds the map's objects, as a <c>mount://</c> path.</summary>
	[Property] public string Path { get; set; }

	protected override Task OnLoad()
	{
		if ( !string.IsNullOrEmpty( Path ) && Components.Get<MapInstance>( FindMode.EverythingInAncestors ) is { } instance )
			Build( instance );
		return Task.CompletedTask;
	}

	void Build( MapInstance instance )
	{
		if ( SceneFile.Load( Path ) is not { GameObjects: { } objects } )
		{
			Log.Warning( $"Doom 3: can't load {Path}" );
			return;
		}

		using var profile = Sandbox.Diagnostics.ProfileScope.Open( "Doom3MapSource.Build" );
		using var scope = Scene.Push();
		using var batch = Scene.BatchGroup();
		foreach ( var json in objects )
		{
			// A client gets the network objects from the host. Those that are copies of prefabs don't have the mode here.
			if ( !Doom3EntitySync.IsAuthority && (json["NetworkMode"] is not JsonValue mode || (NetworkMode)(int)mode != NetworkMode.Never) )
				continue;
			var go = new GameObject( false );
			go.Flags |= GameObjectFlags.NotSaved;
			go.SetParent( instance.GameObject, instance.NoOrigin );
			go.Deserialize( json );
			if ( go.NetworkMode == NetworkMode.Object )
				go.NetworkSpawn();
		}
	}
}
