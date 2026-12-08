using System.Text.Json.Nodes;

namespace IdTech4.Mirror;

/// <summary>
/// The camera mirror: a debugging tool that follows a running dhewm3's camera, so that the two can be compared frame
/// for frame. dhewm3 (the doom3-camera-mirror build) serves its render view over a WebSocket on localhost; this
/// connects to it, puts the main camera where dhewm3's eye is every frame when both run the same map, and on dhewm3's
/// <c>capture</c> saves the mount's picture of that frame beside a record of it.
/// <para>
/// Off unless <c>doom3_mirror 1</c>. It only follows: it sends nothing. Everything of it is in this folder and nothing
/// else uses it, so the folder can be removed.
/// </para>
/// </summary>
public sealed class Doom3Mirror : GameObjectSystem<Doom3Mirror>
{
	[ConVar( "doom3_mirror", Help = "Follow dhewm3's camera over its camera mirror WebSocket (doom3-camera-mirror) and save pairs on its captures" )]
	public static bool Enabled { get; set; }

	[ConVar( "doom3_mirror_port", Help = "The port of dhewm3's camera mirror on localhost (s&box reaches 80, 443, 8080 and 8443 there)" )]
	public static int Port { get; set; } = 8080;

	/// <summary>Where pairs go, in <see cref="FileSystem.Data"/>.</summary>
	public const string Folder = "doom3_mirror";

	/// <summary>Seconds between attempts to connect while dhewm3 isn't there.</summary>
	const float RetrySeconds = 1;

	/// <summary>
	/// Tags that the main camera leaves out while it follows: the view weapon, the local player's body, and (by the
	/// engine's convention for screenshots and cinematics, BaseCombatWeapon.DrawHud) the weapon's crosshair, which is
	/// painted onto the camera rather than drawn by a panel.
	/// </summary>
	static readonly string[] hiddenTags = ["viewmodel", "firstperson", "player", "ui"];

	WebSocket socket;
	bool connecting, connected;
	RealTimeSince sinceAttempt = RetrySeconds;
	string lastFailure;

	MirrorHello hello;
	string newestView;
	readonly Queue<string> captures = new();

	/// <summary>The newest view, put where the mount draws it; null when the camera isn't to follow.</summary>
	internal (Vector3 Position, Rotation Rotation, float FovY)? Follow { get; private set; }

	MirrorView lastView;
	Doom3Entity world;
	bool mapMatches;
	string mismatch;

	// What it changed on the scene, to put back.
	CameraComponent changedCamera;
	CameraComponent.Axis changedAxis;
	readonly List<string> addedTags = [];
	readonly List<ScreenPanel> hiddenPanels = [];
	GameObject modifier;

	// Counts for the log.
	int viewsReceived, viewsApplied, mostInOneFrame, receivedThisFrame;
	long framesSkipped;
	RealTimeSince sinceStats;

	public Doom3Mirror( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 100, Update, "Doom3Mirror.Update" );
		Listen( Stage.FinishUpdate, 100, SaveCaptures, "Doom3Mirror.SaveCaptures" );
	}

	bool Active => Enabled && Game.IsPlaying && Scene is { IsEditor: false } && Scene == Game.ActiveScene;

	void Update()
	{
		if ( !Active )
		{
			if ( socket is not null || changedCamera is not null || modifier.IsValid() )
				Stop( "off" );
			return;
		}

		if ( socket is null && !connecting && sinceAttempt >= RetrySeconds )
			Connect();

		mostInOneFrame = Math.Max( mostInOneFrame, receivedThisFrame );
		receivedThisFrame = 0;

		if ( newestView is not null )
		{
			var text = newestView;
			newestView = null;
			try
			{
				var view = MirrorView.Parse( text );
				if ( lastView is not null && view.Frame > lastView.Frame + 1 )
					framesSkipped += view.Frame - lastView.Frame - 1;
				if ( lastView is null )
					Log.Info( $"doom3_mirror: first view: frame {view.Frame}, game time {view.TimeMs} ms, origin {view.Origin}, fov {view.FovX:0.###} x {view.FovY:0.###}, player view {view.PlayerView}" );
				lastView = view;
				viewsApplied++;
			}
			catch ( Exception ex ) when ( ex is System.Text.Json.JsonException or InvalidOperationException or FormatException )
			{
				Log.Warning( $"doom3_mirror: can't read a view: {ex.Message}" );
			}
		}

		CheckMap();
		Follow = mapMatches && lastView is not null && connected ? Place( lastView ) : null;
		if ( Follow is not null )
			Hide();
		else
			Unhide();

		if ( sinceStats > 10 && connected )
		{
			Log.Info( $"doom3_mirror: last 10 s: {viewsReceived} views received, {viewsApplied} applied, at most {mostInOneFrame} in one frame, {framesSkipped} dhewm3 frames between applied views; newest frame {lastView?.Frame}" );
			viewsReceived = viewsApplied = mostInOneFrame = 0;
			framesSkipped = 0;
			sinceStats = 0;
		}
	}

	/// <summary>Where the mount draws a view of dhewm3's: its Doom coordinates are the map's own, under whatever the map was loaded into.</summary>
	(Vector3 Position, Rotation Rotation, float FovY) Place( MirrorView view )
	{
		var frame = world.GameObject.WorldTransform;
		return (frame.PointToWorld( view.Origin ), frame.Rotation * view.Rotation, view.FovY);
	}

	void CheckMap()
	{
		if ( !world.IsValid() || !world.IsWorld )
			world = Scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld );
		string problem = null;
		if ( hello is null )
			problem = "no hello from dhewm3 yet";
		else if ( hello.Map is null )
			problem = "dhewm3 runs no map";
		else if ( !world.IsValid() )
			problem = $"dhewm3 runs {hello.Game} {hello.Map}, but this scene has no Doom 3 map";
		else if ( !string.Equals( world.MapName, hello.Map, StringComparison.OrdinalIgnoreCase ) || !string.Equals( world.Mount, hello.MountIdent, StringComparison.OrdinalIgnoreCase ) )
			problem = $"dhewm3 runs {hello.Game} {hello.Map}, but this scene is {world.Mount} {world.MapName}: load that map here to follow it";
		mapMatches = problem is null;
		if ( problem != mismatch )
		{
			mismatch = problem;
			if ( problem is not null && hello is not null )
				Log.Warning( $"doom3_mirror: not following: {problem}" );
			else if ( problem is null )
				Log.Info( $"doom3_mirror: following dhewm3 on {hello.Map}" );
		}
	}

	async void Connect()
	{
		connecting = true;
		sinceAttempt = 0;
		var url = $"ws://localhost:{Port}/";
		var attempt = new WebSocket( 256 * 1024 );
		attempt.OnMessageReceived += OnMessage;
		attempt.OnDisconnected += ( status, reason ) => OnDisconnected( attempt, status, reason );
		socket = attempt;
		try
		{
			await attempt.Connect( url );
			if ( socket != attempt )
				return;
			connected = true;
			lastFailure = null;
			Log.Info( $"doom3_mirror: connected to {url}" );
		}
		catch ( Exception ex )
		{
			if ( socket == attempt )
			{
				socket = null;
				// Said once until it changes, as it's tried every second while dhewm3 isn't there.
				if ( ex.Message != lastFailure )
					Log.Info( $"doom3_mirror: can't connect to {url} yet ({ex.Message}); trying every {RetrySeconds} s" );
				lastFailure = ex.Message;
			}
			attempt.Dispose();
		}
		finally
		{
			connecting = false;
		}
	}

	void OnDisconnected( WebSocket which, int status, string reason )
	{
		if ( socket != which )
			return;
		Log.Info( $"doom3_mirror: disconnected ({status} {reason}); reconnecting" );
		socket = null;
		connected = false;
		sinceAttempt = 0;
		hello = null;
		lastView = null;
	}

	void OnMessage( string text )
	{
		// Only the kind of message is read here; views are parsed once a frame, the newest only.
		var type = TypeOf( text );
		switch ( type )
		{
			case "view":
				newestView = text;
				viewsReceived++;
				receivedThisFrame++;
				break;
			case "capture":
				captures.Enqueue( text );
				Log.Info( $"doom3_mirror: capture: {text}" );
				break;
			case "hello":
				try
				{
					hello = MirrorHello.Parse( text );
					lastView = null;
					Log.Info( $"doom3_mirror: hello: {text}" );
					CheckAspect( hello.Width, hello.Height, hello.FovX, hello.FovY );
				}
				catch ( System.Text.Json.JsonException ex )
				{
					Log.Warning( $"doom3_mirror: can't read hello: {ex.Message}" );
				}
				break;
			default:
				Log.Info( $"doom3_mirror: {text}" );
				break;
		}
	}

	static string TypeOf( string text )
	{
		// {"type":"view",... is how dhewm3 writes them; anything else is parsed.
		const string prefix = "{\"type\":\"";
		if ( text.StartsWith( prefix, StringComparison.Ordinal ) )
		{
			int end = text.IndexOf( '"', prefix.Length );
			if ( end > 0 )
				return text[prefix.Length..end];
		}
		try
		{
			return (string)JsonNode.Parse( text )?["type"];
		}
		catch ( System.Text.Json.JsonException )
		{
			return null;
		}
	}

	/// <summary>Square pixels: the two fields of view should give the window's shape.</summary>
	static void CheckAspect( int width, int height, float? fovX, float? fovY )
	{
		if ( fovX is not { } x || fovY is not { } y || width <= 0 || height <= 0 )
			return;
		float shape = MathF.Tan( x.DegreeToRadian() / 2 ) / MathF.Tan( y.DegreeToRadian() / 2 );
		float window = (float)width / height;
		if ( MathF.Abs( shape / window - 1 ) > 0.001f )
			Log.Warning( $"doom3_mirror: dhewm3's field of view {x} x {y} is {shape:0.####} wide to 1 high, but its window is {window:0.####}: pixels aren't square, so the pictures won't line up" );
	}

	/// <summary>Leave the player's HUD, view weapon and body out of the main camera while it follows.</summary>
	void Hide()
	{
		var camera = Scene.Camera;
		if ( camera != changedCamera )
		{
			Unhide();
			if ( !camera.IsValid() )
				return;
			changedCamera = camera;
			changedAxis = camera.FovAxis;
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
		if ( !modifier.IsValid() )
		{
			using ( Scene.Push() )
			{
				modifier = new GameObject( true, "Doom 3 camera mirror" ) { NetworkMode = NetworkMode.Never };
				modifier.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				modifier.AddComponent<Doom3MirrorCamera>();
			}
		}
	}

	void Unhide()
	{
		if ( changedCamera.IsValid() )
		{
			foreach ( var tag in addedTags )
				changedCamera.RenderExcludeTags.Remove( tag );
			changedCamera.FovAxis = changedAxis;
		}
		addedTags.Clear();
		changedCamera = null;
		foreach ( var panel in hiddenPanels )
			if ( panel.IsValid() )
				panel.Enabled = true;
		hiddenPanels.Clear();
	}

	void Stop( string why )
	{
		if ( socket is not null )
			Log.Info( $"doom3_mirror: stopped ({why})" );
		var old = socket;
		socket = null;
		connected = false;
		old?.Dispose();
		hello = null;
		lastView = null;
		newestView = null;
		captures.Clear();
		Follow = null;
		Unhide();
		if ( modifier.IsValid() )
			modifier.Destroy();
		modifier = null;
		mismatch = null;
	}

	public override void Dispose()
	{
		Stop( "scene closed" );
		base.Dispose();
	}

	/// <summary>Saves every capture that came this frame, in order, each from its own view.</summary>
	void SaveCaptures()
	{
		while ( captures.Count > 0 )
		{
			var text = captures.Dequeue();
			try
			{
				SaveCapture( MirrorView.Parse( text ) );
			}
			catch ( Exception ex ) when ( ex is System.Text.Json.JsonException or InvalidOperationException or System.IO.IOException or ArgumentException )
			{
				Log.Warning( $"doom3_mirror: capture not saved: {ex.Message}" );
			}
		}
	}

	void SaveCapture( MirrorView view )
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() )
		{
			Log.Warning( $"doom3_mirror: pair {view.Pair} not saved: no camera" );
			return;
		}
		CheckMap();
		if ( !world.IsValid() )
		{
			Log.Warning( $"doom3_mirror: pair {view.Pair} not saved: {mismatch}" );
			return;
		}
		int width = hello?.Width > 0 ? hello.Width : (int)Screen.Width;
		int height = hello?.Height > 0 ? hello.Height : (int)Screen.Height;
		var place = Place( view );

		// The main camera itself draws it, so that it's drawn as the game mode draws (its post processing, and what
		// the mount does per camera), from the capture's own view. A camera moved after the frame composed its view
		// draws from its own values (CameraComponent.UpdateCameraProjection), which are put back after.
		var position = camera.WorldPosition;
		var rotation = camera.WorldRotation;
		float fov = camera.FieldOfView;
		var axis = camera.FovAxis;
		bool post = camera.EnablePostProcessing;
		bool hidden = changedCamera == camera;
		if ( !hidden )
			Hide();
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
			if ( !hidden )
				Unhide();
		}

		var data = FileSystem.Data;
		data.CreateDirectory( Folder );
		string name = $"pair_{view.Pair:00000}";
		string image = $"{Folder}/{name}_sbox.png";
		string imageRaw = $"{Folder}/{name}_sbox_nopost.png";
		string record = $"{Folder}/{name}.json";
		data.WriteAllBytes( image, withPost.ToPng() );
		data.WriteAllBytes( imageRaw, withoutPost.ToPng() );

		var postProcessing = new JsonArray();
		foreach ( var component in camera.GameObject.Components.GetAll() )
			if ( component is not CameraComponent && component.Enabled )
				postProcessing.Add( component.GetType().Name );
		var json = new JsonObject
		{
			["pair"] = view.Pair,
			["map"] = hello?.Map,
			["game"] = hello?.Game,
			["mount_map"] = world.MapName,
			["mount"] = world.Mount,
			["map_matches"] = mapMatches,
			["dhewm3_image"] = view.Image,
			["dhewm3_image_from_mount"] = ReadDhewm3Image( view.Image ),
			["data_root"] = data.GetFullPath( "" ).Replace( '\\', '/' ),
			["sbox_image"] = data.GetFullPath( image ).Replace( '\\', '/' ),
			["sbox_image_without_post_processing"] = data.GetFullPath( imageRaw ).Replace( '\\', '/' ),
			["sbox_image_post_processing"] = new JsonObject
			{
				["sbox_image"] = post,
				["sbox_image_without_post_processing"] = false,
				["camera_components"] = postProcessing,
			},
			["width"] = width,
			["height"] = height,
			["sbox_camera"] = new JsonObject
			{
				["position"] = Array( place.Position ),
				["forward"] = Array( place.Rotation.Forward ),
				["left"] = Array( place.Rotation.Left ),
				["up"] = Array( place.Rotation.Up ),
				["fov_vertical"] = place.FovY,
				["znear"] = camera.ZNear,
				["map_transform"] = world.GameObject.WorldTransform.ToString(),
			},
			["capture"] = JsonNode.Parse( view.Raw ),
			["hello"] = hello is null ? null : JsonNode.Parse( hello.Raw ),
			["saved"] = DateTime.Now.ToString( "o" ),
		};
		data.WriteAllText( record, json.ToJsonString( new System.Text.Json.JsonSerializerOptions { WriteIndented = true } ) );
		Log.Info( $"doom3_mirror: pair {view.Pair} saved: {data.GetFullPath( image )} ({width}x{height}), dhewm3's: {view.Image}" );
	}

	static JsonArray Array( Vector3 v ) => [v.x, v.y, v.z];

	/// <summary>
	/// Whether the mount's own code can read dhewm3's picture. Game code has no path to the disk but its data folder
	/// (<see cref="FileSystem.Data"/>), so it can only when dhewm3's <c>mirror_dir</c> is inside that folder. Says how it went.
	/// </summary>
	static string ReadDhewm3Image( string image )
	{
		if ( string.IsNullOrEmpty( image ) )
			return "no path";
		var data = FileSystem.Data;
		string root = data.GetFullPath( "" ).Replace( '\\', '/' ).TrimEnd( '/' ) + "/";
		if ( !image.StartsWith( root, StringComparison.OrdinalIgnoreCase ) )
			return $"not readable: outside the data folder {root}";
		string relative = image[root.Length..];
		try
		{
			var bytes = data.ReadAllBytes( relative ).ToArray();
			var bitmap = Bitmap.CreateFromBytes( bytes );
			return bitmap is null ? $"read {bytes.Length} bytes as {relative}, not decoded" : $"read as {relative}: {bitmap.Width}x{bitmap.Height}";
		}
		catch ( Exception ex ) when ( ex is System.IO.IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException )
		{
			return $"not readable as {relative}: {ex.Message}";
		}
	}
}

/// <summary>
/// Puts the main camera at dhewm3's view, after everything else that moves it (the player's view, weapons, kicks).
/// Made by <see cref="Doom3Mirror"/> while it follows.
/// </summary>
[Hide]
public sealed class Doom3MirrorCamera : Component, ICameraModifier
{
	int ICameraModifier.CameraOrder => int.MaxValue;

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( camera != Scene.Camera || Doom3Mirror.Get( Scene )?.Follow is not { } follow )
			return;
		view.Position = follow.Position;
		view.Rotation = follow.Rotation;
		// dhewm3's vertical angle, so the picture's height matches at any window shape
		camera.FovAxis = CameraComponent.Axis.Vertical;
		view.FieldOfView = follow.FovY;
		// Onto the camera itself too, as PlayerController does with its view: the mount's code that culls or turns things
		// for the camera (Doom3Gui.IsShown, particles, the sound listener) reads the camera's own transform.
		camera.WorldPosition = view.Position;
		camera.WorldRotation = view.Rotation;
		camera.FieldOfView = view.FieldOfView;
	}
}
