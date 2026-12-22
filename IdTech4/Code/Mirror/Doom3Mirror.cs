using System.Text.Json.Nodes;

namespace IdTech4.Mirror;

/// <summary>
/// The camera mirror: a debugging tool that follows a running dhewm3's camera, so that the two can be compared frame
/// for frame. dhewm3 (the doom3-camera-mirror build) serves its render view over a WebSocket on localhost; this
/// connects to it, puts the main camera where dhewm3's eye is every frame when both run the same map, and on dhewm3's
/// <c>capture</c> saves the mount's picture of that frame, dhewm3's own picture (sent over the socket, protocol 2) and
/// a record of both (<see cref="MirrorPairs"/>), then opens the note form (<see cref="Doom3MirrorForm"/>).
/// <para>
/// Off unless <c>doom3_mirror 1</c>. It only follows: it sends nothing. Everything of it is in this folder, but
/// <see cref="Doom3Position"/> and <see cref="Doom3CameraTrack"/> use its helpers, so the folder can't go without them.
/// </para>
/// </summary>
public sealed class Doom3Mirror : GameObjectSystem<Doom3Mirror>
{
	[ConVar( "doom3_mirror", Help = "Follow dhewm3's camera over its camera mirror WebSocket (doom3-camera-mirror) and save pairs on its captures" )]
	public static bool Enabled { get; set; }

	[ConVar( "doom3_mirror_port", Help = "The port of dhewm3's camera mirror on localhost (s&box reaches 80, 443, 8080 and 8443 there)" )]
	public static int Port { get; set; } = 8080;

	[ConVar( "doom3_mirror_form", Help = "Open the note form on each capture (the list of pairs without a note opens with F7 or doom3_mirror_notes either way)" )]
	public static bool OpenFormOnCapture { get; set; } = true;

	/// <summary>Opens the note form on the oldest pair that has no note, or its list when there's none.</summary>
	[ConCmd( "doom3_mirror_notes", Help = "Open the camera mirror's note form on the pairs that have no note yet" )]
	public static void OpenNotes()
	{
		if ( Game.ActiveScene is { } scene && Get( scene ) is { } mirror )
			mirror.ShowUnnoted();
	}

	/// <summary>Where everything of the mirror goes, in <see cref="FileSystem.Data"/>.</summary>
	public const string Folder = "doom3_mirror";

	/// <summary>The key that opens the list of pairs without a note, when s&amp;box has the keyboard.</summary>
	public const string NotesKey = "F7";

	/// <summary>Seconds between attempts to connect while dhewm3 isn't there.</summary>
	const float RetrySeconds = 1;

	/// <summary>An attempt to connect still unfinished after this long is given up.</summary>
	const float ConnectTimeoutSeconds = 15;

	/// <summary>
	/// The largest message the socket takes. dhewm3's image chunks are at most 1 MiB; a message that fills the buffer
	/// exactly kills the engine's receive loop (<c>Utility/WebSocket.cs</c>), so there's room above that. The engine
	/// allows up to 4 MiB.
	/// </summary>
	const int MaxMessageBytes = 2 * 1024 * 1024;

	/// <summary>A PNG bigger than this from dhewm3 is refused rather than allocated (a 4K window uncompressed is ~25 MB).</summary>
	const int MaxImageBytes = 96 * 1024 * 1024;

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

	/// <summary>Everything but views, in the order it came: captures, images and their chunks, errors, disconnects.</summary>
	readonly Queue<Incoming> incoming = new();
	readonly record struct Incoming( string Type, string Text, byte[] Data );

	/// <summary>Captures saved whose picture from dhewm3 is still to come: dhewm3's pair number to the mount's pair.</summary>
	readonly Dictionary<int, string> awaitingImage = [];
	ImageAssembly image;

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

	// The note form: its own object, spared from the panel hiding.
	GameObject formObject;
	Doom3MirrorForm form;

	// Counts for the log.
	int viewsReceived, viewsApplied, mostInOneFrame, receivedThisFrame;
	long framesSkipped;
	RealTimeSince sinceStats;

	public Doom3Mirror( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 100, Update, "Doom3Mirror.Update" );
		Listen( Stage.FinishUpdate, 100, ProcessIncoming, "Doom3Mirror.ProcessIncoming" );
	}

	bool Active => Enabled && Game.IsPlaying && Scene is { IsEditor: false } && Scene == Game.ActiveScene;

	/// <summary>Whether the note form is up; while it is, the game gets no input.</summary>
	internal bool FormOpen => form.IsValid() && form.IsOpen;

	// Profiler scopes, under the engine's System.Doom3Mirror.Doom3Mirror.Update.
	static readonly Sandbox.Diagnostics.ProfileScope ScopeParse = new( "Doom3Mirror.ParseView" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeHide = new( "Doom3Mirror.Hide" );

	void Update()
	{
		if ( !Active )
		{
			if ( socket is not null || changedCamera is not null || modifier.IsValid() || formObject.IsValid() )
				Stop( "off" );
			return;
		}

		if ( FormOpen )
		{
			// Typing in the form mustn't move the player or fire: the engine hands keys to the game whenever no panel
			// has focus (UISystem), so the game's input is suppressed for the frame as long as the form is up.
			Input.Suppressed = true;
		}
		else if ( Input.Keyboard.Pressed( NotesKey ) )
		{
			ShowUnnoted();
		}

		if ( connecting && sinceAttempt > ConnectTimeoutSeconds )
		{
			// An attempt that never finished (seen after hotloads in the editor): drop it and try again.
			Log.Warning( $"doom3_mirror: connecting took over {ConnectTimeoutSeconds} s; trying again" );
			var stale = socket;
			socket = null;
			connecting = false;
			stale?.Dispose();
		}
		if ( socket is null && !connecting && sinceAttempt >= RetrySeconds )
			Connect();

		mostInOneFrame = Math.Max( mostInOneFrame, receivedThisFrame );
		receivedThisFrame = 0;

		if ( newestView is not null )
		{
			using var parseScope = ScopeParse.Start();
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
		using ( ScopeHide.Start() )
		{
			if ( Follow is not null )
				Hide();
			else
				Unhide();
		}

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
		var (position, rotation) = MapToWorld( world, view.Origin, view.Rotation );
		return (position, rotation, view.FovY);
	}

	/// <summary>
	/// A place in a Doom 3 map's own coordinates and axes (Doom units, x forward, y left, z up, as the game and its console
	/// give them) to the scene's: the map's world entity is the frame, so whatever the map was loaded under moves it too.
	/// </summary>
	internal static (Vector3 Position, Rotation Rotation) MapToWorld( Doom3Entity world, Vector3 origin, Rotation rotation )
	{
		var frame = world.GameObject.WorldTransform;
		return (frame.PointToWorld( origin ), frame.Rotation * rotation);
	}

	/// <summary>The other way from <see cref="MapToWorld"/>: a place in the scene to the map's own coordinates and axes.</summary>
	internal static (Vector3 Position, Rotation Rotation) WorldToMap( Doom3Entity world, Vector3 position, Rotation rotation )
	{
		var frame = world.GameObject.WorldTransform;
		return (frame.PointToLocal( position ), frame.Rotation.Inverse * rotation);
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
		var attempt = new WebSocket( MaxMessageBytes );
		attempt.OnMessageReceived += OnMessage;
		attempt.OnDataReceived += data => OnData( attempt, data );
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
			// Not when this attempt was given up and a newer one is under way.
			if ( socket == attempt || socket is null )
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
		// In order with what came before it, so a picture cut off by it is recorded as such.
		incoming.Enqueue( new Incoming( "disconnected", $"{status} {reason}", null ) );
	}

	/// <summary>A binary message: a chunk of a capture's PNG. The span is the socket's pooled buffer, so it's copied now.</summary>
	void OnData( WebSocket which, Span<byte> data )
	{
		if ( socket != which )
			return;
		incoming.Enqueue( new Incoming( "chunk", null, data.ToArray() ) );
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
				incoming.Enqueue( new Incoming( type, text, null ) );
				Log.Info( $"doom3_mirror: capture: {text}" );
				break;
			case "image":
			case "image_end":
			case "error":
				incoming.Enqueue( new Incoming( type, text, null ) );
				Log.Info( $"doom3_mirror: {text}" );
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
			if ( panel.Enabled && panel.GameObject != formObject )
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
		// Nothing is rendered while stopping (the scene may be closing): captures not yet saved are dropped, as are the
		// pictures still on their way, and pairs waiting for dhewm3's picture are recorded as cut off.
		int dropped = incoming.Count( x => x.Type == "capture" );
		if ( dropped > 0 )
			Log.Warning( $"doom3_mirror: {dropped} capture(s) not saved: the mirror stopped ({why})" );
		incoming.Clear();
		try
		{
			OnCutOff( $"mirror stopped ({why})" );
		}
		catch ( Exception ex ) when ( ex is System.IO.IOException or InvalidOperationException or ArgumentException )
		{
			Log.Warning( $"doom3_mirror: while stopping: {ex.Message}" );
		}
		hello = null;
		lastView = null;
		newestView = null;
		Follow = null;
		Unhide();
		if ( modifier.IsValid() )
			modifier.Destroy();
		modifier = null;
		if ( formObject.IsValid() )
			formObject.Destroy();
		formObject = null;
		form = null;
		mismatch = null;
	}

	public override void Dispose()
	{
		Stop( "scene closed" );
		base.Dispose();
	}

	/// <summary>Handles everything but views that came this frame, in order, each capture rendered from its own view.</summary>
	void ProcessIncoming()
	{
		while ( incoming.Count > 0 )
		{
			var message = incoming.Dequeue();
			try
			{
				switch ( message.Type )
				{
					case "capture":
						OnCapture( MirrorView.Parse( message.Text ) );
						break;
					case "image":
						OnImageStart( MirrorImageStart.Parse( message.Text ) );
						break;
					case "chunk":
						OnChunk( message.Data );
						break;
					case "image_end":
						OnImageEnd( (int?)JsonNode.Parse( message.Text )?["pair"] ?? 0 );
						break;
					case "error":
						OnError( JsonNode.Parse( message.Text ) as JsonObject, message.Text );
						break;
					case "disconnected":
						OnCutOff( message.Text );
						break;
				}
			}
			catch ( Exception ex ) when ( ex is System.Text.Json.JsonException or InvalidOperationException or System.IO.IOException or ArgumentException or FormatException )
			{
				Log.Warning( $"doom3_mirror: {message.Type} not handled: {ex.Message}" );
			}
		}
	}

	void OnCapture( MirrorView view )
	{
		var id = SaveCapture( view );
		if ( id is null )
			return;
		if ( hello?.ImagesFollow == true )
		{
			awaitingImage[view.Pair] = id;
			SetImageStatus( id, "waiting", "dhewm3 sends it over the socket after the capture" );
		}
		else
		{
			// Protocol 1, or mirror_sendImage 0: only the path, which the mount can read only inside its data folder.
			TakeImageFromPath( id, view.Image, hello is null ? "no hello" : $"protocol {hello.Protocol}, send_image {hello.SendImage}" );
		}
		if ( OpenFormOnCapture )
			ShowForm( id );
		else
			RefreshForm();
	}

	void OnImageStart( MirrorImageStart start )
	{
		if ( image is not null )
			FinishImage( $"cut off: another image ({start.Pair}) started before image_end" );
		awaitingImage.TryGetValue( start.Pair, out var id );
		if ( start.Bytes <= 0 || start.Bytes > MaxImageBytes || start.Chunks <= 0 )
		{
			Log.Warning( $"doom3_mirror: image of dhewm3's pair {start.Pair} refused: {start.Bytes} bytes in {start.Chunks} chunks" );
			if ( id is not null )
				SetImageStatus( id, "refused", $"{start.Bytes} bytes in {start.Chunks} chunks" );
			image = new ImageAssembly( start, null, null );
			return;
		}
		image = new ImageAssembly( start, id, new byte[start.Bytes] );
		if ( id is null )
			Log.Warning( $"doom3_mirror: image of dhewm3's pair {start.Pair} comes for no saved capture; read and dropped" );
	}

	void OnChunk( byte[] data )
	{
		if ( image is null )
		{
			Log.Warning( $"doom3_mirror: a binary message of {data.Length} bytes outside image and image_end; dropped" );
			return;
		}
		image.Add( data );
	}

	void OnImageEnd( int pair )
	{
		if ( image is null || image.Start.Pair != pair )
		{
			Log.Warning( $"doom3_mirror: image_end for dhewm3's pair {pair}, but the image under way is {image?.Start.Pair.ToString() ?? "none"}" );
			return;
		}
		FinishImage( null );
	}

	/// <summary>Ends the image under way: saved when complete, recorded as what arrived otherwise.</summary>
	void FinishImage( string cutOff )
	{
		var done = image;
		image = null;
		if ( done is null )
			return;
		awaitingImage.Remove( done.Start.Pair );
		if ( done.Id is null || done.Buffer is null )
			return;

		var status = new JsonObject
		{
			["bytes_expected"] = done.Start.Bytes,
			["bytes_received"] = done.Received,
			["chunks_expected"] = done.Start.Chunks,
			["chunks_received"] = done.Chunks,
			["largest_chunk"] = done.Largest,
			["format"] = done.Start.Format,
		};
		if ( cutOff is null && done.Problem is null && done.Received == done.Start.Bytes && done.Chunks == done.Start.Chunks )
		{
			FileSystem.Data.WriteAllBytes( MirrorPairs.PathOf( done.Id, MirrorPairs.Dhewm3Image ), done.Buffer );
			var bitmap = Bitmap.CreateFromBytes( done.Buffer );
			status["status"] = "received";
			status["file"] = MirrorPairs.Dhewm3Image;
			status["width"] = bitmap?.Width;
			status["height"] = bitmap?.Height;
			status["detail"] = bitmap is null ? "saved, but it didn't decode" : $"{done.Start.Bytes} bytes in {done.Chunks} chunks, {bitmap.Width}x{bitmap.Height}";
			Log.Info( $"doom3_mirror: dhewm3's picture of its pair {done.Start.Pair} saved with pair {done.Id}: {status["detail"]}" );
		}
		else
		{
			status["status"] = "incomplete";
			status["detail"] = cutOff ?? done.Problem ?? $"{done.Received} of {done.Start.Bytes} bytes in {done.Chunks} of {done.Start.Chunks} chunks at image_end";
			Log.Warning( $"doom3_mirror: dhewm3's picture of its pair {done.Start.Pair} not saved with pair {done.Id}: {status["detail"]}" );
		}
		MirrorPairs.Update( done.Id, record => record["dhewm3_image"] = status );
		RefreshForm();
	}

	void OnError( JsonObject error, string text )
	{
		if ( (string)error?["what"] != "image" )
			return;
		// The capture it belongs to came right before it; the error is said to carry no pair, so take its pair if it
		// has one, else the newest capture still waiting.
		int? pair = (int?)error["pair"];
		string id = null;
		if ( pair is { } p )
			awaitingImage.Remove( p, out id );
		else if ( awaitingImage.Count > 0 )
		{
			var newest = awaitingImage.MaxBy( x => x.Key );
			id = newest.Value;
			awaitingImage.Remove( newest.Key );
		}
		if ( id is null )
			return;
		var record = MirrorPairs.Read( id );
		TakeImageFromPath( id, (string)record?["dhewm3_image_path"], $"dhewm3 couldn't send it: {text}" );
		RefreshForm();
	}

	/// <summary>The connection ended (or the mirror stopped): pictures still to come won't.</summary>
	void OnCutOff( string why )
	{
		if ( image is not null )
			FinishImage( $"cut off: connection ended ({why})" );
		foreach ( var (pair, id) in awaitingImage )
		{
			SetImageStatus( id, "never arrived", $"connection ended before dhewm3 sent the picture of its pair {pair} ({why})" );
			Log.Warning( $"doom3_mirror: dhewm3's picture of its pair {pair} never arrived for pair {id} ({why})" );
		}
		awaitingImage.Clear();
		RefreshForm();
	}

	static void SetImageStatus( string id, string status, string detail )
	{
		MirrorPairs.Update( id, record => record["dhewm3_image"] = new JsonObject { ["status"] = status, ["detail"] = detail } );
	}

	/// <summary>
	/// dhewm3's picture from its path. Game code has no path to the disk but its data folder (<see cref="FileSystem.Data"/>),
	/// so it can read it only when dhewm3's <c>mirror_dir</c> is inside that folder; otherwise the record keeps the path only.
	/// </summary>
	static void TakeImageFromPath( string id, string path, string why )
	{
		string status, detail;
		if ( string.IsNullOrEmpty( path ) )
			(status, detail) = ("path only", "no path");
		else
		{
			var data = FileSystem.Data;
			string root = data.GetFullPath( "" ).Replace( '\\', '/' ).TrimEnd( '/' ) + "/";
			if ( !path.StartsWith( root, StringComparison.OrdinalIgnoreCase ) )
				(status, detail) = ("path only", $"outside the data folder {root}, so the mount can't read it");
			else
			{
				string relative = path[root.Length..];
				try
				{
					var bytes = data.ReadAllBytes( relative ).ToArray();
					var bitmap = Bitmap.CreateFromBytes( bytes );
					data.WriteAllBytes( MirrorPairs.PathOf( id, MirrorPairs.Dhewm3Image ), bytes );
					(status, detail) = ("copied", $"read as {relative}: {bytes.Length} bytes, {(bitmap is null ? "not decoded" : $"{bitmap.Width}x{bitmap.Height}")}");
				}
				catch ( Exception ex ) when ( ex is System.IO.IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException )
				{
					(status, detail) = ("path only", $"not readable as {relative}: {ex.Message}");
				}
			}
		}
		MirrorPairs.Update( id, record =>
		{
			var o = new JsonObject { ["status"] = status, ["detail"] = $"{detail} ({why})" };
			if ( status == "copied" )
				o["file"] = MirrorPairs.Dhewm3Image;
			record["dhewm3_image"] = o;
		} );
	}

	/// <summary>Renders the mount's pictures of a capture's view and saves them with the record. Returns the pair, or null.</summary>
	string SaveCapture( MirrorView view )
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() )
		{
			Log.Warning( $"doom3_mirror: dhewm3's pair {view.Pair} not saved: no camera" );
			return null;
		}
		CheckMap();
		if ( !world.IsValid() )
		{
			Log.Warning( $"doom3_mirror: dhewm3's pair {view.Pair} not saved: {mismatch}" );
			return null;
		}
		int width = hello?.Width > 0 ? hello.Width : (int)Screen.Width;
		int height = hello?.Height > 0 ? hello.Height : (int)Screen.Height;
		var place = Place( view );

		// The main camera itself draws it, so that it's drawn as the game mode draws (its post processing, and what
		// the mount does per camera), from the capture's own view. A camera moved after the frame composed its view
		// draws from its own values (CameraComponent.UpdateCameraProjection), which are put back after. Without UI, so
		// the note form never ends up in a picture.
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
		var id = MirrorPairs.NewId();
		data.WriteAllBytes( MirrorPairs.PathOf( id, MirrorPairs.SboxImage ), withPost.ToPng() );
		data.WriteAllBytes( MirrorPairs.PathOf( id, MirrorPairs.SboxImageRaw ), withoutPost.ToPng() );

		var postProcessing = new JsonArray();
		foreach ( var component in camera.GameObject.Components.GetAll() )
			if ( component is not CameraComponent && component.Enabled )
				postProcessing.Add( component.GetType().Name );
		var record = new JsonObject
		{
			["record"] = "doom3_mirror pair",
			["version"] = 2,
			["id"] = id,
			["number"] = MirrorPairs.Number( id ),
			["folder"] = MirrorPairs.FullPathOf( id, "" ),
			["dhewm3_pair"] = view.Pair,
			["dhewm3_image_path"] = view.Image,
			["dhewm3_image"] = new JsonObject { ["status"] = "pending" },
			["sbox_image"] = MirrorPairs.SboxImage,
			["sbox_image_without_post_processing"] = MirrorPairs.SboxImageRaw,
			["map"] = hello?.Map,
			["game"] = hello?.Game,
			["mount_map"] = world.MapName,
			["mount"] = world.Mount,
			["map_matches"] = mapMatches,
			["time_ms"] = view.TimeMs,
			["player_view"] = view.PlayerView,
			["frozen"] = view.Frozen,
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
			["note"] = null,
		};
		MirrorPairs.Write( id, record );
		Log.Info( $"doom3_mirror: pair {id} saved (dhewm3's pair {view.Pair}): {MirrorPairs.FullPathOf( id, MirrorPairs.SboxImage )} ({width}x{height}), dhewm3's: {view.Image}" );
		return id;
	}

	static JsonArray Array( Vector3 v ) => [v.x, v.y, v.z];

	/// <summary>The form's object: a screen panel of its own, made when first needed, never saved or networked.</summary>
	Doom3MirrorForm EnsureForm()
	{
		if ( form.IsValid() )
			return form;
		using ( Scene.Push() )
		{
			formObject = new GameObject( true, "Doom 3 camera mirror form" ) { NetworkMode = NetworkMode.Never };
			formObject.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var panel = formObject.AddComponent<ScreenPanel>();
			panel.ZIndex = 10000;
			form = formObject.AddComponent<Doom3MirrorForm>();
		}
		return form;
	}

	/// <summary>Opens the form on a pair just captured, unless it's in use; then the pair waits in the list.</summary>
	void ShowForm( string id )
	{
		var f = EnsureForm();
		if ( f.IsOpen && f.Busy )
		{
			f.Refresh();
			return;
		}
		f.ShowPair( id );
	}

	void RefreshForm()
	{
		if ( form.IsValid() )
			form.Refresh();
	}

	internal void ShowUnnoted()
	{
		if ( !Active )
			return;
		var f = EnsureForm();
		var first = MirrorPairs.Unnoted().FirstOrDefault();
		if ( first is null )
			f.ShowList();
		else
			f.ShowPair( first );
	}

	/// <summary>A PNG from dhewm3 being put together from its chunks.</summary>
	sealed class ImageAssembly( MirrorImageStart start, string id, byte[] buffer )
	{
		public MirrorImageStart Start = start;
		public string Id = id;
		public byte[] Buffer = buffer;
		public int Received, Chunks, Largest;
		public string Problem;

		public void Add( byte[] data )
		{
			Chunks++;
			Largest = Math.Max( Largest, data.Length );
			if ( Buffer is null )
				return;
			if ( Received + data.Length > Buffer.Length )
			{
				Problem ??= $"more than the {Buffer.Length} bytes announced (chunk {Chunks} of {data.Length} bytes)";
				return;
			}
			data.CopyTo( Buffer, Received );
			Received += data.Length;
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
