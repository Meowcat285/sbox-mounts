using System.Text.Json;
using System.Text.Json.Nodes;

namespace IdTech4.Mirror;

/// <summary>
/// Re-renders the mount's picture of a saved pair from its record, without dhewm3: <c>doom3_mirror_reshoot &lt;pair&gt;
/// [label]</c>. The camera is held at the pair's view for a few frames first, so that what the mount culls or turns for
/// the camera (GUIs, particles) follows it, then the main camera draws it as a capture does (with and without post
/// processing). It loads nothing: the scene's Doom 3 map must be the pair's.
/// <para>
/// The pictures go to <c>doom3_mirror/reshoots/&lt;pair&gt;_&lt;label&gt;.png</c> (and <c>_nopost.png</c>, plus a
/// <c>.json</c> with the view and the scene's state) in <see cref="FileSystem.Data"/>, never into the pair's folder.
/// Game time isn't set to the pair's: animated things differ.
/// </para>
/// </summary>
[Hide]
public sealed class Doom3MirrorReshoot : Component, ICameraModifier
{
	public const string Root = Doom3Mirror.Folder + "/reshoots";

	/// <summary>Frames the camera is held at the view before it draws.</summary>
	const int HoldFrames = 3;

	static readonly string[] hiddenTags = ["viewmodel", "firstperson", "player", "ui"];

	/// <summary>
	/// Re-renders pair <paramref name="pair"/> (its number, <c>0001</c>, or its whole folder name) into
	/// <c>doom3_mirror/reshoots/</c>, named with <paramref name="label"/> (letters, digits, <c>-</c> and <c>_</c>).
	/// </summary>
	[ConCmd( "doom3_mirror_reshoot", Help = "Re-render a saved camera mirror pair's mount picture from its record: doom3_mirror_reshoot <pair number or folder> [label]" )]
	public static void Reshoot( string pair, string label = "reshoot" )
	{
		var scene = Game.ActiveScene;
		if ( scene is null || scene.IsEditor )
		{
			Log.Warning( "doom3_mirror_reshoot: needs a running game scene with the pair's map" );
			return;
		}
		var id = Resolve( pair );
		if ( id is null )
		{
			Log.Warning( $"doom3_mirror_reshoot: no saved pair \"{pair}\" in {MirrorPairs.Root}" );
			return;
		}
		// One at a time: two would fight over the camera while they hold it.
		if ( scene.GetAllComponents<Doom3MirrorReshoot>().Any() )
		{
			Log.Warning( $"doom3_mirror_reshoot: another re-shoot is under way; run {id} after it has written its picture" );
			return;
		}
		label = Clean( label );
		using ( scene.Push() )
		{
			var go = new GameObject( true, $"Doom 3 mirror reshoot {id}" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var shot = go.AddComponent<Doom3MirrorReshoot>();
			shot.PairId = id;
			shot.Label = label;
		}
	}

	/// <summary>The pair's folder name from a number or a folder name.</summary>
	static string Resolve( string pair )
	{
		if ( string.IsNullOrWhiteSpace( pair ) )
			return null;
		pair = pair.Trim();
		var ids = MirrorPairs.Ids().ToList();
		if ( ids.Contains( pair ) )
			return pair;
		if ( int.TryParse( pair, out var n ) )
			return ids.LastOrDefault( x => MirrorPairs.Number( x ) == n );
		return null;
	}

	static string Clean( string label )
	{
		var chars = (label ?? "").Where( c => char.IsAsciiLetterOrDigit( c ) || c is '-' or '_' ).ToArray();
		return chars.Length > 0 ? new string( chars ) : "reshoot";
	}

	public string PairId { get; set; }
	public string Label { get; set; }

	JsonObject record;
	MirrorView view;
	Doom3Entity world;
	(Vector3 Position, Rotation Rotation, float FovY) place;
	int width, height, frames;
	bool failed;

	CameraComponent camera;
	readonly List<string> addedTags = [];
	readonly List<ScreenPanel> hiddenPanels = [];

	protected override void OnStart()
	{
		record = MirrorPairs.Read( PairId );
		if ( record?["capture"] is not JsonObject capture )
		{
			Fail( "its record has no capture" );
			return;
		}
		view = MirrorView.Parse( capture.ToJsonString() );
		world = Scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld );
		string map = (string)record["mount_map"] ?? (string)record["map"];
		string mount = (string)record["mount"];
		if ( !world.IsValid() )
		{
			Fail( $"this scene has no Doom 3 map; the pair is {mount} {map}" );
			return;
		}
		if ( !string.Equals( world.MapName, map, StringComparison.OrdinalIgnoreCase ) || mount is not null && !string.Equals( world.Mount, mount, StringComparison.OrdinalIgnoreCase ) )
		{
			Fail( $"this scene is {world.Mount} {world.MapName}, the pair is {mount} {map}: load that map first" );
			return;
		}
		var frame = world.GameObject.WorldTransform;
		place = (frame.PointToWorld( view.Origin ), frame.Rotation * view.Rotation, view.FovY);
		width = (int?)record["width"] ?? 1920;
		height = (int?)record["height"] ?? 1080;
		if ( width <= 0 || height <= 0 )
			(width, height) = (1920, 1080);
		Log.Info( $"doom3_mirror_reshoot: {PairId} ({map}): holding the camera at {view.Origin} for {HoldFrames} frames" );
	}

	void Fail( string why )
	{
		Log.Warning( $"doom3_mirror_reshoot: {PairId} not re-shot: {why}" );
		failed = true;
		GameObject.Destroy();
	}

	int ICameraModifier.CameraOrder => int.MaxValue;

	void ICameraModifier.ModifyCamera( CameraComponent cam, ref CameraView v )
	{
		if ( failed || view is null || cam != Scene.Camera )
			return;
		v.Position = place.Position;
		v.Rotation = place.Rotation;
		cam.FovAxis = CameraComponent.Axis.Vertical;
		v.FieldOfView = place.FovY;
		// Onto the camera itself, as Doom3MirrorCamera does: the mount's culling reads the camera's own transform.
		cam.WorldPosition = v.Position;
		cam.WorldRotation = v.Rotation;
		cam.FieldOfView = v.FieldOfView;
	}

	protected override void OnUpdate()
	{
		if ( failed || view is null )
			return;
		Hide();
		if ( ++frames <= HoldFrames )
			return;
		try
		{
			Render();
		}
		finally
		{
			failed = true;
			Unhide();
			GameObject.Destroy();
		}
	}

	void Render()
	{
		if ( !camera.IsValid() )
		{
			Log.Warning( $"doom3_mirror_reshoot: {PairId} not re-shot: no camera" );
			return;
		}
		var position = camera.WorldPosition;
		var rotation = camera.WorldRotation;
		float fov = camera.FieldOfView;
		var axis = camera.FovAxis;
		bool post = camera.EnablePostProcessing;
		var withPost = new Bitmap( width, height );
		var withoutPost = new Bitmap( width, height );
		try
		{
			camera.WorldPosition = place.Position;
			camera.WorldRotation = place.Rotation;
			camera.FieldOfView = place.FovY;
			camera.FovAxis = CameraComponent.Axis.Vertical;
			camera.RenderToBitmap( withPost, false );
			camera.EnablePostProcessing = false;
			camera.RenderToBitmap( withoutPost, false );
		}
		finally
		{
			camera.EnablePostProcessing = post;
			camera.WorldPosition = position;
			camera.WorldRotation = rotation;
			camera.FieldOfView = fov;
			camera.FovAxis = axis;
		}

		var data = FileSystem.Data;
		data.CreateDirectory( Root );
		string name = $"{Root}/{PairId}_{Label}";
		data.WriteAllBytes( $"{name}.png", withPost.ToPng() );
		data.WriteAllBytes( $"{name}_nopost.png", withoutPost.ToPng() );

		var postProcessing = new JsonArray();
		foreach ( var component in camera.GameObject.Components.GetAll() )
			if ( component is not CameraComponent && component.Enabled )
				postProcessing.Add( component.GetType().Name );
		var info = new JsonObject
		{
			["record"] = "doom3_mirror reshoot",
			["pair"] = PairId,
			["label"] = Label,
			["image"] = $"{PairId}_{Label}.png",
			["image_without_post_processing"] = $"{PairId}_{Label}_nopost.png",
			["post_processing"] = post,
			["camera_components"] = postProcessing,
			["mount_map"] = world.MapName,
			["mount"] = world.Mount,
			["width"] = width,
			["height"] = height,
			["position"] = new JsonArray( place.Position.x, place.Position.y, place.Position.z ),
			["fov_vertical"] = place.FovY,
			["frames_held"] = HoldFrames,
			["pair_time_ms"] = view.TimeMs,
			["game_time_ms"] = Doom3ScriptSystem.Get( Scene )?.GameTime,
			["saved"] = DateTime.Now.ToString( "o" ),
		};
		data.WriteAllText( $"{name}.json", info.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
		Log.Info( $"doom3_mirror_reshoot: {PairId} re-shot: {data.GetFullPath( $"{name}.png" )?.Replace( '\\', '/' )}" );
	}

	/// <summary>Leaves the player's HUD, view weapon and body out, as the mirror does while it follows.</summary>
	void Hide()
	{
		var cam = Scene.Camera;
		if ( cam != camera )
		{
			Unhide();
			camera = cam;
			if ( !camera.IsValid() )
				return;
			foreach ( var tag in hiddenTags )
				if ( !camera.RenderExcludeTags.Has( tag ) )
				{
					camera.RenderExcludeTags.Add( tag );
					addedTags.Add( tag );
				}
		}
		foreach ( var panel in Scene.GetAllComponents<ScreenPanel>() )
			if ( panel.Enabled )
			{
				panel.Enabled = false;
				hiddenPanels.Add( panel );
			}
	}

	void Unhide()
	{
		if ( camera.IsValid() )
			foreach ( var tag in addedTags )
				camera.RenderExcludeTags.Remove( tag );
		addedTags.Clear();
		foreach ( var panel in hiddenPanels )
			if ( panel.IsValid() )
				panel.Enabled = true;
		hiddenPanels.Clear();
	}

	protected override void OnDestroy()
	{
		Unhide();
	}
}
