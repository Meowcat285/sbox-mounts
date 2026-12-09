using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using IdTech4.Mirror;

namespace IdTech4;

/// <summary>
/// A camera track for repeatable performance tests (a developer tool): a path through a Doom 3 map that plays back at a
/// fixed step of track time per drawn frame, so two runs draw the same views in the same order whatever their frame rate.
/// <para>
/// Tracks are text files in <see cref="FileSystem.Data"/> under <c>doom3_tracks/&lt;name&gt;.txt</c>, one instruction a
/// line, in the map's own coordinates (Doom units and axes, as <c>doom3_pos</c> prints them):
/// <list type="bullet">
/// <item><c>map game/mars_city1</c>: the map the track is for (checked when playing).</item>
/// <item><c>key x y z pitch yaw roll</c>: a camera key.</item>
/// <item><c>pair 0022</c>: the camera of a saved mirror pair (<c>doom3_mirror/pairs</c>).</item>
/// <item>a whole <c>doom3_pos</c> line, pasted: its Doom eye and angles.</item>
/// <item><c>seconds 2.5</c>: track time from each following key to the next (default 2).</item>
/// <item><c>hold 1</c>: stay at the last key for that long.</item>
/// <item><c>fov 73.74</c>: the vertical field of view while playing (default: the camera's own).</item>
/// <item><c># …</c>: a comment.</item>
/// </list>
/// Positions between keys follow a Catmull-Rom curve through them; rotations turn evenly from key to key.
/// </para>
/// <para>
/// <c>doom3_track_play</c> turns the local player's camera controls off while it plays and puts them back after; the
/// engine's profiler is started and stopped from outside (its capture API is internal to the engine), around the
/// play: the track logs when it starts and ends, and <see cref="IsPlaying"/> says whether one is still playing.
/// </para>
/// </summary>
[Hide]
public sealed class Doom3CameraTrack : Component, ICameraModifier
{
	public const string Folder = "doom3_tracks";

	const float DefaultSeconds = 2;

	enum Mode { Play, Record }

	struct Key
	{
		public Vector3 Origin;
		public Rotation Rotation;
		/// <summary>Track time from this key to the next.</summary>
		public float Seconds;
	}

	/// <summary>True while a track plays in the active scene.</summary>
	public static bool IsPlaying => Game.ActiveScene?.GetAllComponents<Doom3CameraTrack>().Any( x => x.mode == Mode.Play ) ?? false;

	/// <summary>The last finished play: name, frames drawn, wall seconds.</summary>
	public static string LastResult { get; private set; }

	[ConCmd( "doom3_track_play", Help = "Play a camera track from doom3_tracks/<name>.txt at a fixed track time per drawn frame: doom3_track_play <name> [ms of track time per frame, default 16.667]" )]
	public static void Play( string name, float frameMs = 1000f / 60 )
	{
		if ( Start( name, Mode.Play ) is { } track )
			track.frameSeconds = Math.Clamp( frameMs, 0.1f, 1000 ) / 1000;
	}

	[ConCmd( "doom3_track_record", Help = "Record the camera into doom3_tracks/<name>.txt until doom3_track_stop: doom3_track_record <name> [seconds between keys, default 0.25]" )]
	public static void Record( string name, float interval = 0.25f )
	{
		if ( Start( name, Mode.Record ) is { } track )
			track.interval = Math.Clamp( interval, 0.02f, 10 );
	}

	[ConCmd( "doom3_track_stop", Help = "Stop the camera track that plays or records (a recording is saved)" )]
	public static void Stop()
	{
		foreach ( var track in Game.ActiveScene?.GetAllComponents<Doom3CameraTrack>().ToArray() ?? [] )
			track.Finish( "stopped" );
	}

	[ConCmd( "doom3_track_add", Help = "Add the camera where it is now as a key at the end of doom3_tracks/<name>.txt (made if missing)" )]
	public static void Add( string name )
	{
		var scene = Game.ActiveScene;
		var world = WorldOf( scene );
		if ( world is null || scene.Camera is not { } camera || Clean( name ) is not { } file )
		{
			Log.Warning( "doom3_track_add: needs a Doom 3 map, a camera and a name" );
			return;
		}
		var path = $"{Folder}/{file}.txt";
		var text = FileSystem.Data.FileExists( path ) ? FileSystem.Data.ReadAllText( path ) : $"map {world.MapName}\n";
		if ( text.Length > 0 && !text.EndsWith( '\n' ) )
			text += "\n";
		var (origin, rotation) = Doom3Mirror.WorldToMap( world, camera.WorldPosition, camera.WorldRotation );
		text += KeyLine( origin, rotation ) + "\n";
		FileSystem.Data.CreateDirectory( Folder );
		FileSystem.Data.WriteAllText( path, text );
		Log.Info( $"doom3_track_add: {path}: {KeyLine( origin, rotation )}" );
	}

	static Doom3CameraTrack Start( string name, Mode mode )
	{
		var scene = Game.ActiveScene;
		var verb = mode == Mode.Play ? "doom3_track_play" : "doom3_track_record";
		if ( scene is null || scene.IsEditor || WorldOf( scene ) is not { } world )
		{
			Log.Warning( $"{verb}: needs a running game scene with a Doom 3 map" );
			return null;
		}
		if ( Clean( name ) is not { } file )
		{
			Log.Warning( $"{verb}: give a track name (letters, digits, - and _)" );
			return null;
		}
		if ( scene.GetAllComponents<Doom3CameraTrack>().Any() )
		{
			Log.Warning( $"{verb}: a track is already playing or recording; doom3_track_stop first" );
			return null;
		}
		var keys = new List<Key>();
		float? fov = null;
		if ( mode == Mode.Play && !Load( file, world, keys, out fov ) )
			return null;
		using ( scene.Push() )
		{
			var go = new GameObject( true, $"Doom 3 camera track {file}" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var track = go.AddComponent<Doom3CameraTrack>();
			track.mode = mode;
			track.file = file;
			track.world = world;
			track.keys = keys;
			track.fovY = fov;
			return track;
		}
	}

	Mode mode;
	string file;
	Doom3Entity world;
	List<Key> keys;
	float? fovY;
	float frameSeconds = 1f / 60;
	float interval = 0.25f;

	float trackTime, total;
	int frames;
	RealTimeSince sinceStart, sinceSample;
	bool done;
	readonly List<PlayerController> controllers = [];
	readonly StringBuilder recorded = new();

	protected override void OnStart()
	{
		sinceStart = 0;
		if ( mode == Mode.Record )
		{
			recorded.Append( "map " ).Append( world.MapName ).Append( "\nseconds " ).Append( N( interval ) ).Append( '\n' );
			Sample();
			Log.Info( $"doom3_track_record: recording {file} every {interval} s; doom3_track_stop saves it" );
			return;
		}
		total = 0;
		for ( int i = 0; i < keys.Count - 1; i++ )
			total += keys[i].Seconds;
		foreach ( var pc in Scene.GetAllComponents<PlayerController>() )
		{
			if ( pc.IsProxy || !pc.UseCameraControls )
				continue;
			pc.UseCameraControls = false;
			controllers.Add( pc );
		}
		Log.Info( $"doom3_track_play: {file} started: {keys.Count} keys, {total:0.##} s of track time at {frameSeconds * 1000:0.###} ms a frame ({MathF.Ceiling( total / frameSeconds )} frames)" );
	}

	protected override void OnDestroy()
	{
		foreach ( var pc in controllers )
		{
			if ( pc.IsValid() )
				pc.UseCameraControls = true;
		}
		controllers.Clear();
	}

	int ICameraModifier.CameraOrder => int.MaxValue;

	void ICameraModifier.ModifyCamera( CameraComponent cam, ref CameraView v )
	{
		if ( mode != Mode.Play || done || cam != Scene.Camera || !world.IsValid() || keys.Count == 0 )
			return;
		var (origin, rotation) = Evaluate( trackTime );
		var (position, worldRotation) = Doom3Mirror.MapToWorld( world, origin, rotation );
		v.Position = position;
		v.Rotation = worldRotation;
		// Onto the camera itself too: the mount culls and turns things (GUIs, particles) by the camera's own transform.
		cam.WorldPosition = position;
		cam.WorldRotation = worldRotation;
		if ( fovY is { } fov )
		{
			cam.FovAxis = CameraComponent.Axis.Vertical;
			v.FieldOfView = fov;
			cam.FieldOfView = fov;
		}
	}

	protected override void OnUpdate()
	{
		if ( done )
			return;
		if ( !world.IsValid() )
		{
			Finish( "the map went away" );
			return;
		}
		if ( mode == Mode.Record )
		{
			if ( sinceSample >= interval )
				Sample();
			return;
		}
		// One fixed step of track time per drawn frame; the first frame shows the first key.
		if ( frames++ > 0 )
			trackTime += frameSeconds;
		if ( trackTime > total )
			Finish( "finished" );
	}

	void Sample()
	{
		sinceSample = 0;
		if ( Scene.Camera is not { } camera )
			return;
		var (origin, rotation) = Doom3Mirror.WorldToMap( world, camera.WorldPosition, camera.WorldRotation );
		recorded.Append( KeyLine( origin, rotation ) ).Append( '\n' );
	}

	void Finish( string why )
	{
		if ( done )
			return;
		done = true;
		if ( mode == Mode.Record )
		{
			Sample();
			FileSystem.Data.CreateDirectory( Folder );
			FileSystem.Data.WriteAllText( $"{Folder}/{file}.txt", recorded.ToString() );
			Log.Info( $"doom3_track_record: {file} saved ({Folder}/{file}.txt, {sinceStart:0.#} s)" );
		}
		else
		{
			LastResult = $"{file}: {why}, {frames} frames in {(float)sinceStart:0.###} s";
			Log.Info( $"doom3_track_play: {LastResult}" );
		}
		GameObject.Destroy();
	}

	(Vector3 Origin, Rotation Rotation) Evaluate( float t )
	{
		if ( keys.Count == 1 )
			return (keys[0].Origin, keys[0].Rotation);
		int i = 0;
		while ( i < keys.Count - 2 && t >= keys[i].Seconds )
		{
			t -= keys[i].Seconds;
			i++;
		}
		float f = keys[i].Seconds > 0 ? Math.Clamp( t / keys[i].Seconds, 0, 1 ) : 1;
		var p0 = keys[Math.Max( i - 1, 0 )].Origin;
		var p1 = keys[i].Origin;
		var p2 = keys[i + 1].Origin;
		var p3 = keys[Math.Min( i + 2, keys.Count - 1 )].Origin;
		// A hold (two keys at one place) stays put; the curve's tangents would otherwise swing it about.
		if ( p1 == p2 )
			return (p1, Rotation.Slerp( keys[i].Rotation, keys[i + 1].Rotation, f ));
		// Uniform Catmull-Rom through p1 and p2.
		float f2 = f * f, f3 = f2 * f;
		var origin = 0.5f * (2 * p1 + (p2 - p0) * f + (2 * p0 - 5 * p1 + 4 * p2 - p3) * f2 + (3 * p1 - p0 - 3 * p2 + p3) * f3);
		return (origin, Rotation.Slerp( keys[i].Rotation, keys[i + 1].Rotation, f ));
	}

	// "doom eye (x y z) angles (pitch p yaw y roll r)", as doom3_pos prints it.
	static readonly Regex positionLine = new( @"doom eye \(([-\d.eE+]+) ([-\d.eE+]+) ([-\d.eE+]+)\) angles \(pitch ([-\d.eE+]+) yaw ([-\d.eE+]+) roll ([-\d.eE+]+)\)", RegexOptions.Compiled );

	static bool Load( string file, Doom3Entity world, List<Key> keys, out float? fov )
	{
		fov = null;
		var path = $"{Folder}/{file}.txt";
		if ( !FileSystem.Data.FileExists( path ) )
		{
			Log.Warning( $"doom3_track_play: no {path} in the data folder" );
			return false;
		}
		float seconds = DefaultSeconds;
		int number = 0;
		foreach ( var raw in FileSystem.Data.ReadAllText( path ).Split( '\n' ) )
		{
			number++;
			var line = raw.Trim();
			if ( line.Length == 0 || line.StartsWith( '#' ) )
				continue;
			var match = positionLine.Match( line );
			if ( match.Success )
			{
				var v = Enumerable.Range( 1, 6 ).Select( x => F( match.Groups[x].Value ) ).ToArray();
				AddKey( new Vector3( v[0], v[1], v[2] ), Rotation.From( v[3], v[4], v[5] ) );
				continue;
			}
			var parts = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			switch ( parts[0] )
			{
				case "map":
					if ( parts.Length > 1 && !string.Equals( parts[1], world.MapName, StringComparison.OrdinalIgnoreCase ) )
					{
						Log.Warning( $"doom3_track_play: {path} is for {parts[1]}, this scene is {world.MapName}" );
						return false;
					}
					break;
				case "key" when parts.Length >= 7:
					AddKey( new Vector3( F( parts[1] ), F( parts[2] ), F( parts[3] ) ), Rotation.From( F( parts[4] ), F( parts[5] ), F( parts[6] ) ) );
					break;
				case "pair" when parts.Length >= 2:
					if ( !PairKey( parts[1], out var origin, out var rotation ) )
					{
						Log.Warning( $"doom3_track_play: {path}:{number}: no saved pair {parts[1]} with a capture" );
						return false;
					}
					AddKey( origin, rotation );
					break;
				case "seconds" when parts.Length >= 2:
					seconds = Math.Max( 0, F( parts[1] ) );
					break;
				case "hold" when parts.Length >= 2 && keys.Count > 0:
					var last = keys[^1];
					var held = keys[^1] with { Seconds = Math.Max( 0, F( parts[1] ) ) };
					keys[^1] = held;
					AddKey( last.Origin, last.Rotation );
					break;
				case "fov" when parts.Length >= 2:
					fov = F( parts[1] );
					break;
				default:
					Log.Warning( $"doom3_track_play: {path}:{number}: can't read \"{line}\"" );
					return false;
			}
		}
		if ( keys.Count == 0 )
		{
			Log.Warning( $"doom3_track_play: {path} has no keys" );
			return false;
		}
		return true;

		void AddKey( Vector3 origin, Rotation rotation ) => keys.Add( new Key { Origin = origin, Rotation = rotation, Seconds = seconds } );
	}

	/// <summary>A saved mirror pair's camera, in map coordinates.</summary>
	static bool PairKey( string pair, out Vector3 origin, out Rotation rotation )
	{
		origin = default;
		rotation = Rotation.Identity;
		var ids = MirrorPairs.Ids().ToList();
		var id = ids.Contains( pair ) ? pair : int.TryParse( pair, out var n ) ? ids.LastOrDefault( x => MirrorPairs.Number( x ) == n ) : null;
		if ( id is null || MirrorPairs.Read( id )?["capture"] is not System.Text.Json.Nodes.JsonObject capture )
			return false;
		var view = MirrorView.Parse( capture.ToJsonString() );
		if ( view is null )
			return false;
		origin = view.Origin;
		rotation = view.Rotation;
		return true;
	}

	static Doom3Entity WorldOf( Scene scene ) => scene?.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld && !string.IsNullOrEmpty( x.MapName ) );

	static string Clean( string name )
	{
		var chars = (name ?? "").Where( c => char.IsAsciiLetterOrDigit( c ) || c is '-' or '_' ).ToArray();
		return chars.Length > 0 ? new string( chars ) : null;
	}

	static string KeyLine( Vector3 origin, Rotation rotation )
	{
		var a = rotation.Angles();
		return $"key {N( origin.x )} {N( origin.y )} {N( origin.z )} {N( a.pitch )} {N( a.yaw )} {N( a.roll )}";
	}

	static float F( string s ) => float.Parse( s, NumberStyles.Float, CultureInfo.InvariantCulture );

	static string N( float f )
	{
		var text = f.ToString( "0.###", CultureInfo.InvariantCulture );
		return text == "-0" ? "0" : text;
	}
}
