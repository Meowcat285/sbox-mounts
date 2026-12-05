using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// Says which Doom 3 map a scene holds, so that a client that joins can build it. Every machine builds the map itself
/// (see <c>MapBuilder.SetNetworkModes</c>): none of its objects is in the scene that the host sends, but this one's.
/// <para>
/// When the map was loaded by a MapInstance, the client's own MapInstance loads it too and this does nothing. When the
/// map's scene is the one being played (as when it's played from the editor), nothing else would: the client then
/// loads the map's scene from its own mount here and makes the objects that the host left out, under this one.
/// </para>
/// </summary>
[Title( "Doom 3 Map Source" ), Category( "Doom 3" ), Icon( "map" )]
public sealed class Doom3MapSource : Component
{
	/// <summary>The map's scene in the mount, as a <c>mount://</c> path.</summary>
	[Property] public string Path { get; set; }

	bool built;

	protected override Task OnLoad()
	{
		Build();
		return Task.CompletedTask;
	}

	// In case it wasn't there while the scene loaded.
	protected override void OnStart() => Build();

	void Build()
	{
		if ( built || Scene.IsEditor || Doom3EntitySync.IsAuthority || string.IsNullOrEmpty( Path ) )
			return;
		built = true;
		// A MapInstance that it's under loads the map on this machine as well. It goes with that map then: a client's
		// MapInstance keeps the snapshot objects under it when it unloads (sbox-public MapInstance.UnloadMap), so one
		// from the host's snapshot would be left behind by every map change after the join.
		if ( Components.Get<MapInstance>( FindMode.EverythingInAncestors ) is not null )
		{
			GameObject.NetworkMode = NetworkMode.Never;
			return;
		}
		if ( SceneFile.Load( Path ) is not { GameObjects: { } objects } )
		{
			Log.Warning( $"Doom 3: can't load {Path} to build the host's map here" );
			return;
		}

		using var scope = Scene.Push();
		int count = 0;
		foreach ( var json in objects )
		{
			// Only what the host left out: network objects come from it, and so did this.
			if ( json["NetworkMode"] is not JsonValue mode || (NetworkMode)(int)mode != NetworkMode.Never )
				continue;
			var go = new GameObject( false );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.SetParent( GameObject, true );
			go.Deserialize( json );
			count++;
		}
		Log.Info( $"Doom 3: built {count} objects of {Path} for the host's map" );
	}
}
