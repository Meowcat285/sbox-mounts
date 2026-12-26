using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Shared implementation for idTech 4 games, whose content lives in pk4 archives.
/// </summary>
public abstract class IdTech4Mount : BaseGameMount
{
	protected abstract long AppId { get; }

	/// <summary>The Steam app whose install folder holds the game's folders (<see cref="AppId"/> unless the game shares another's install).</summary>
	protected virtual long InstallAppId => AppId;

	/// <summary>The folders that the game's archives are in. Those of later ones override earlier ones.</summary>
	protected abstract IReadOnlyList<string> Folders { get; }

	/// <summary>The folder that has to have archives for the game to count as installed (the game's own, the last one).</summary>
	protected virtual string OwnFolder => Folders[^1];

	/// <summary>Folders of materials that are only for something other than surfaces.</summary>
	protected virtual IReadOnlyList<string> ExcludedMaterials => ["lights/", "fogs/", "guis/", "gfx/", "fonts/", "ui/", "video/", "splash/", "sound/", "_"];

	public override long? SteamAppId => AppId;

	BaseFileSystem fileSystem;

	/// <summary>The number of the first archive of <see cref="OwnFolder"/> in <see cref="Files"/>.</summary>
	int ownArchives;
	/// <summary>The names of the images the game has, listed or not.</summary>
	readonly HashSet<string> textures = [];
	readonly HashSet<string> materials = [];
	readonly Dictionary<ImageProgram, WeakReference<Texture>> programs = [];
	readonly Dictionary<ImageProgram, WeakReference<Texture>> streamed = [];
	readonly Dictionary<string, WeakReference<Texture>> cubes = [];
	readonly Dictionary<string, WeakReference<Material>> builtMaterials = [];
	Texture flatNormal;
	Material invisible;
	Texture noFalloff, black;

	internal GameFiles Files { get; private set; }
	internal Decls Decls { get; private set; }

	readonly Dictionary<string, (Proc Proc, CollisionMap Collision)> mapBrushModels = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Keeps a map's brush models (its entities' inline models, not its areas or its world collision) once its scene is built,
	/// for what scripts make or change while it runs (<see cref="Doom3Spawner"/>): reading and parsing comm1's 27 MB
	/// <c>.proc</c> and 15 MB <c>.cm</c> again took 600 to 800 ms.
	/// </summary>
	internal void KeepBrushModels( string map, Proc proc, CollisionMap collision )
	{
		if ( proc is not null )
			foreach ( var key in proc.Models.Keys.Where( x => x.StartsWith( Proc.AreaPrefix ) ).ToArray() )
				proc.Models.Remove( key );
		collision?.Models.Remove( CollisionMap.World );
		lock ( mapBrushModels )
			mapBrushModels[map] = (proc, collision);
	}

	/// <summary>A map's brush models kept by <see cref="KeepBrushModels"/>, if its scene was built in this session and is still loaded.</summary>
	internal (Proc Proc, CollisionMap Collision)? BrushModelsOf( string map )
	{
		lock ( mapBrushModels )
			return map is not null && mapBrushModels.TryGetValue( map, out var kept ) ? kept : null;
	}

	/// <summary>What a map collides with but its world's polygons: as it's kept, or read again for a scene that was built in an earlier session.</summary>
	internal CollisionMap CollisionOf( string map )
	{
		if ( BrushModelsOf( map ) is { } kept )
			return kept.Collision;
		var path = $"maps/{map}.cm";
		return Files?.Has( path ) == true ? new CollisionMap( Files.Read( path ) ) : null;
	}

	internal void ForgetBrushModels( string map )
	{
		lock ( mapBrushModels )
			mapBrushModels.Remove( map );
	}

	Gui.GuiResources guis;

	/// <summary>The game's GUIs, their fonts and the materials of their backgrounds.</summary>
	internal Gui.GuiResources Guis => Files is null ? null : guis ??= new Gui.GuiResources( this );

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( InstallAppId ) )
			return;

		fileSystem = context.GetFileSystem( InstallAppId );
		IsInstalled = fileSystem is not null && fileSystem.DirectoryExists( OwnFolder ) && Archives( OwnFolder ).Any();
	}

	/// <summary>In the order that they're loaded in.</summary>
	IEnumerable<string> Archives( string folder ) => fileSystem.FindFile( folder, "*.pk4" ).Select( x => $"{folder}/{x}" ).Order( StringComparer.OrdinalIgnoreCase );

	protected override Task Mount( MountContext context )
	{
		if ( fileSystem is null )
			return Task.CompletedTask;

		Files = new GameFiles();
		ownArchives = 0;
		foreach ( var folder in Folders )
		{
			if ( folder == OwnFolder )
				ownArchives = Files.ArchiveCount;
			foreach ( var archive in Archives( folder ) )
				Files.Add( () => fileSystem.OpenRead( archive ) );
		}

		Decls = new Decls( Files );
		foreach ( var error in Decls.Errors )
			Log.Trace( error );

		hidden = new( StringComparer.OrdinalIgnoreCase );
		AddTextures( context );
		AddMaterials( context );
		AddModels( context );
		AddSounds( context );
		AddWeapons( context );
		AddMonsters( context );
		AddMaps( context );
		AddHiddenFolders( context );

		IsMounted = true;
		return Task.CompletedTask;
	}

	/// <summary>
	/// Whether a file is this game's own: from an archive of <see cref="OwnFolder"/>, which is every file for a game that's in
	/// one folder. Those of an earlier folder (base's, for Resurrection of Evil) are listed by that game's mount.
	/// </summary>
	bool IsOwn( string path ) => ownArchives == 0 || path is not null && Files.ArchiveOf( path ) >= ownArchives;

	/// <summary>The resources that aren't listed (see <see cref="HiddenFolderLoader"/>), by their paths in the mount, with extensions.</summary>
	Dictionary<string, (ResourceType Type, Func<ResourceLoader> Make)> hidden = new( StringComparer.OrdinalIgnoreCase );

	static readonly Dictionary<ResourceType, string> extensions = new()
	{
		{ ResourceType.Model, ".vmdl" }, { ResourceType.Scene, ".scene" }, { ResourceType.Texture, ".vtex" }, { ResourceType.Sound, ".vsnd" },
		{ ResourceType.Material, ".vmat" }, { ResourceType.PrefabFile, ".prefab" },
	};

	/// <summary>
	/// A resource of the game's own is listed as before; one that isn't (see <see cref="IsOwn"/>) isn't registered, but still
	/// loads by its path, through <see cref="HiddenFolderLoader"/>. One at the top of the mount can't be, so it's listed.
	/// </summary>
	void Add( MountContext context, ResourceType type, string path, Func<ResourceLoader> make, bool own )
	{
		path = path.Replace( '\\', '/' ).Trim( '/' );
		if ( own || !path.Contains( '/' ) )
		{
			context.Add( type, path, make() );
			return;
		}
		if ( extensions.TryGetValue( type, out var extension ) && !path.EndsWith( extension, StringComparison.OrdinalIgnoreCase ) )
			path += extension;
		hidden[path] = (type, make);
	}

	/// <summary>A loader for a resource that isn't listed, by its path in the mount, or null if there's none.</summary>
	internal ResourceLoader MakeHidden( string path, out ResourceType type )
	{
		if ( hidden.TryGetValue( path, out var entry ) )
		{
			type = entry.Type;
			return entry.Make();
		}
		type = default;
		return null;
	}

	void AddHiddenFolders( MountContext context )
	{
		foreach ( var folder in hidden.Keys.Select( x => x[..x.IndexOf( '/' )] ).Distinct( StringComparer.OrdinalIgnoreCase ) )
			context.Add( ResourceType.None, folder, new HiddenFolderLoader() );
	}

	void AddTextures( MountContext context )
	{
		var names = Files.Paths.Where( x => x.EndsWith( ".tga" ) ).Select( x => x[..^".tga".Length] )
			.Concat( Files.Paths.Where( x => x.StartsWith( "dds/" ) && x.EndsWith( ".dds" ) ).Select( x => x["dds/".Length..^".dds".Length] ) )
			// Those are of what's made out of other images.
			.Where( x => !x.StartsWith( "addnormals/" ) && !x.StartsWith( "heightmap/" ) && !x.StartsWith( "makealpha/" ) && !x.StartsWith( "makeintensity/" ) );
		foreach ( var name in names )
		{
			if ( !textures.Add( name ) )
				continue;
			// Its own if either of its files is (a replaced image).
			var path = name;
			Add( context, ResourceType.Texture, name, () => new TextureLoader( path ), IsOwn( $"{name}.tga" ) || IsOwn( $"dds/{name}.dds" ) );
		}
	}

	void AddMaterials( MountContext context )
	{
		foreach ( var decl in Decls.Materials.Values )
		{
			if ( decl.IsInvisible || decl.IsLight || ExcludedMaterials.Any( x => decl.Name.StartsWith( x ) ) )
				continue;
			bool own = IsOwn( Decls.MaterialSources.GetValueOrDefault( decl.Name ) );
			if ( decl.IsSky )
			{
				var sky = decl;
				if ( SkyCube( decl ) is not null )
					Add( context, ResourceType.Material, decl.Name, () => new SkyLoader( sky ), own );
				continue;
			}
			if ( !materials.Add( decl.Name ) )
				continue;
			var name = decl.Name;
			Add( context, ResourceType.Material, name, () => new MaterialLoader( name ), own );
		}
	}

	/// <summary>The models that are props, which collide by one hull (see <see cref="ModelLoader"/>); null until mounted.</summary>
	internal ModelProps Props { get; private set; }

	void AddModels( MountContext context )
	{
		var skins = new ModelSkins( Decls, Files.Paths.Where( x => x.EndsWith( ".script" ) ).Select( Files.ReadText ) );
		var props = Props = new ModelProps( Decls );
		foreach ( var path in Files.Paths.Where( GameFiles.IsStaticModel ).ToArray() )
		{
			var prop = props.Find( path );
			Add( context, ResourceType.Model, path, () => new ModelLoader( path, skins, prop ) { Flags = ResourceFlags.NeverRagdoll }, IsOwn( path ) );
		}

		var skeletons = Decls.Models.Values.Select( x => (Decl: x, Decls.Resolve( x ).Mesh) ).Where( x => x.Mesh is not null ).ToLookup( x => x.Mesh, x => x.Decl );
		var actors = ActorModels();
		foreach ( var path in Files.Paths.Where( x => x.EndsWith( ".md5mesh" ) ).ToArray() )
		{
			var decls = skeletons[path].ToArray();
			bool isActor = decls.Any( x => actors.ContainsKey( x.Name ) );
			var figure = decls.Select( x => (Model: x, Figure: actors.GetValueOrDefault( x.Name )) ).FirstOrDefault( x => x.Figure is not null );
			// Its own also if a model decl of it is (new animations for a mesh of base's).
			bool own = IsOwn( path ) || decls.Any( x => IsOwn( Decls.ModelSources.GetValueOrDefault( x.Name ) ) );
			Add( context, ResourceType.Model, path, () => new SkinnedModelLoader( path, skins, decls, isActor, figure ), own );
		}
	}

	/// <summary>Those of the game's classes that are flesh wherever their materials don't say (in gamex86.dll).</summary>
	static readonly HashSet<string> actorClasses = new( StringComparer.OrdinalIgnoreCase ) { "idActor", "idPlayer", "idAI", "idAI_Vagary" };

	/// <summary>
	/// The names of the models of characters, monsters and players, each with the articulated figure that most of its
	/// entityDefs give it (<c>ragdoll</c>, whose own <c>model</c> can be another: a zombie's figure fits several), or null.
	/// </summary>
	Dictionary<string, string> ActorModels() => Decls.Entities.Values
		.Where( x => actorClasses.Contains( Decls.ValueOf( x, "spawnclass" ) ?? "" ) )
		.Select( x => (Model: Decls.ValueOf( x, "model" )?.ToLowerInvariant(), Figure: Decls.ValueOf( x, "ragdoll" )?.ToLowerInvariant()) )
		.Where( x => x.Model is not null )
		.GroupBy( x => x.Model )
		.ToDictionary( x => x.Key, x => x.Where( y => Decls.Figures.ContainsKey( y.Figure ?? "" ) ).GroupBy( y => y.Figure ).MaxBy( y => y.Count() )?.Key );

	void AddSounds( MountContext context )
	{
		// Every file can loop: an entity's s_looping key loops a shader that doesn't. The game's default sound (what a missing
		// shader plays) is at the root.
		foreach ( var path in Files.Paths.Where( x => (x.StartsWith( "sound/" ) || x == DefaultSoundFile) && (x.EndsWith( ".wav" ) || x.EndsWith( ".ogg" )) ).ToArray() )
		{
			bool own = IsOwn( path );
			Add( context, ResourceType.Sound, path, () => new SoundFileLoader( path, false ), own );
			Add( context, ResourceType.Sound, $"{path}.loop", () => new SoundFileLoader( path, true ) { Flags = ResourceFlags.DeveloperOnly }, own );
		}
		foreach ( var (name, shader) in Decls.Sounds )
			Add( context, ResourceType.GameResource, SoundPath( shader.Name ), () => new SoundShaderLoader( shader ), IsOwn( Decls.SoundSources.GetValueOrDefault( name ) ) );
	}

	static string SoundPath( string shader ) => $"sounds/{shader.ToLowerInvariant()}.sound";

	/// <summary>
	/// The scripts that the game compiles, in order. gamex86.dll compiles <c>script/doom_main.script</c>; Resurrection of
	/// Evil's then adds <c>script/&lt;fs_game_base&gt;_main.script</c> and <c>script/&lt;fs_game&gt;_main.script</c> if
	/// they're there (d3xp/gamex86.dll 0x10042b3e), which is <c>script/d3xp_main.script</c>.
	/// </summary>
	protected virtual IReadOnlyList<string> ScriptFiles => ["script/doom_main.script"];

	/// <summary>
	/// Whether the game's code keeps a weapon's clip apart from the ammo carried (see <see cref="Weapons.IWeaponWorld.ClipApart"/>):
	/// Resurrection of Evil's does, for all its weapons; base Doom 3's counts the clip as carried.
	/// </summary>
	public virtual bool ClipApartFromInventory => false;

	readonly object scriptsLock = new();
	Scripting.ScriptProgram scripts;
	bool scriptsFailed;

	/// <summary>The game's scripts, compiled the first time they're needed, or null if they don't compile.</summary>
	internal Scripting.ScriptProgram Scripts
	{
		get
		{
			lock ( scriptsLock )
			{
				if ( scripts is not null || scriptsFailed || Files is null )
					return scripts;
				var watch = System.Diagnostics.Stopwatch.StartNew();
				try
				{
					var preprocessor = new Scripting.ScriptPreprocessor( path => Files.Has( path ) ? Files.ReadText( path ) : null );
					var compiler = new Scripting.ScriptCompiler();
					foreach ( var file in ScriptFiles.Where( Files.Has ) )
					{
						preprocessor.Add( file );
						compiler.Compile( preprocessor.TakeTokens() );
					}
					scripts = compiler.Program;
					foreach ( var (name, path) in preprocessor.Paths )
						scripts.SourcePaths[name] = path;
					Log.Info( $"{Title}: compiled {scripts.Functions.Count} script functions in {watch.ElapsedMilliseconds} ms" );
				}
				catch ( Scripting.ScriptCompileException ex )
				{
					scriptsFailed = true;
					Log.Warning( $"{Title}: scripts don't compile: {ex.Message}" );
				}
				return scripts;
			}
		}
	}

	/// <summary>The game's scripts if they've been compiled, without compiling them.</summary>
	internal Scripting.ScriptProgram CompiledScripts
	{
		get
		{
			lock ( scriptsLock )
				return scripts;
		}
	}

	/// <summary>
	/// The path of a sound file that a sound shader lists. Some are listed as wav files that are only there as ogg files
	/// (such as the soul cube's <c>energize_01</c>), so those are taken instead.
	/// </summary>
	string FindSoundPath( string path )
	{
		if ( Files is null )
			return null;
		if ( Files.Has( path ) )
			return path;
		var ogg = $"{GameFiles.WithoutExtension( path )}.ogg";
		return Files.Has( ogg ) ? ogg : null;
	}

	internal SoundFile FindSoundFile( string path, bool loop ) =>
		FindSoundPath( path ) is { } found ? SoundFile.Load( $"mount://{Ident}/{found}{(loop ? ".loop" : "")}.vsnd" ) : null;

	/// <summary>The file a missing sound plays (Doom3.exe's default sound shader text, 0x773b0c: <c>_default.wav</c>, shipped as ogg).</summary>
	const string DefaultSoundFile = "_default.ogg";

	/// <summary>How long the default sound plays, in milliseconds (see <see cref="SoundLength"/>).</summary>
	const int DefaultSoundLength = 185;

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, SoundShaderDecl> implicitSounds = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// A sound shader by name, as the game looks one up for an entity (the decl manager call at gamex86.dll 0x10022c40, asked to
	/// make what's missing): the declared one; for a name that's a sound file, one generated from it with the parser's
	/// defaults (Doom3.exe 0x773b68); for anything else, the default sound, which the game plays as a beep while
	/// s_playDefaultSound is 1 (its default, Doom3.exe 0x7daaa0). Null for an empty name, or if the game isn't mounted here.
	/// </summary>
	internal SoundShaderDecl FindSoundShader( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) || Decls is null )
			return null;
		name = name.Trim();
		if ( Decls.Sounds.TryGetValue( name.ToLowerInvariant(), out var shader ) )
			return shader;
		return implicitSounds.GetOrAdd( name, x =>
		{
			var path = GameFiles.Normalize( x );
			return FindSoundPath( path ) is not null ? SoundShaderDecl.Implicit( path ) with { Name = x } : new SoundShaderDecl( x, [DefaultSoundFile] );
		} );
	}

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Length, int Channels)> soundHeaders = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// How long a sound file plays in milliseconds, as the game counts it (see <see cref="Formats.SoundLength"/>). The default
	/// sound is 185 ms in the game (dhewm3 trace, Mars City 1: func_static_2027's missing shader "guisounds"), not the length of
	/// the shipped _default.ogg (124 ms): a generated 8192 samples at 44.1 kHz would give that (assumed), and a file a shader
	/// lists that isn't shipped (1,008 such references in base) is taken to get the same.
	/// </summary>
	internal int SoundLength( string path ) => SoundHeader( path ).Length;

	/// <summary>How many channels a sound file has (2 for stereo, which the game never places), 1 if it can't be read.</summary>
	internal int SoundChannels( string path ) => Math.Max( SoundHeader( path ).Channels, 1 );

	(int Length, int Channels) SoundHeader( string path ) => string.IsNullOrEmpty( path ) ? (0, 0) : soundHeaders.GetOrAdd( path, x =>
	{
		if ( x == DefaultSoundFile || FindSoundPath( x ) is not { } found )
			return (DefaultSoundLength, 1);
		try
		{
			var data = Files.Read( found );
			return (Formats.SoundLength.Milliseconds( data ), Formats.SoundLength.Channels( data ));
		}
		catch ( Exception )
		{
			return (0, 0);
		}
	} );

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, float[]> soundRanges = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// The peak to peak range, over full scale, of a sound file's 512 samples at 44.1 kHz around a place in it (seconds): the
	/// game keeps such peaks per 512 samples for the amplitude that materials read (Doom3.exe 0x4f54c2..0x4f55dd reads a pair of
	/// 16-bit values per 512-sample block). Decoded through the engine the first time it's asked for (the downmixed samples of
	/// the file, so stereo counts as one); 0 until then.
	/// </summary>
	internal float SoundRange( string path, float seconds )
	{
		if ( string.IsNullOrEmpty( path ) )
			return 0;
		if ( !soundRanges.TryGetValue( path, out var ranges ) )
		{
			if ( soundRanges.TryAdd( path, null ) )
				_ = DecodeRanges( path );
			return 0;
		}
		if ( ranges is null || ranges.Length == 0 )
			return 0;
		int block = (int)(seconds * 44100 / 512);
		return ranges[Math.Clamp( block, 0, ranges.Length - 1 )];
	}

	async Task DecodeRanges( string path )
	{
		var ranges = Array.Empty<float>();
		try
		{
			if ( SoundFileFor( path, false ) is { } file && await file.GetSamplesAsync() is { Length: > 0 } samples )
			{
				int rate = file.Rate > 0 ? file.Rate : 44100;
				float perBlock = 512f * rate / 44100;
				int count = Math.Max( (int)MathF.Ceiling( samples.Length / perBlock ), 1 );
				ranges = new float[count];
				for ( int b = 0; b < count; b++ )
				{
					int from = (int)(b * perBlock), to = Math.Min( (int)((b + 1) * perBlock), samples.Length );
					int min = 0, max = 0;
					for ( int i = from; i < to; i++ )
					{
						min = Math.Min( min, samples[i] );
						max = Math.Max( max, samples[i] );
					}
					ranges[b] = (max - min) / 32767f;
				}
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: can't decode {path} for its amplitude: {ex.Message}" );
		}
		soundRanges[path] = ranges;
	}

	/// <summary>
	/// A sound file as a sound the engine can play, looped or not; the default sound for one that isn't shipped (the game
	/// beeps while s_playDefaultSound is 1); null for no path.
	/// </summary>
	internal SoundFile SoundFileFor( string path, bool loop ) => string.IsNullOrEmpty( path ) ? null : FindSoundFile( path, loop ) ?? FindSoundFile( DefaultSoundFile, loop );

	/// <summary>A sound shader as a sound event, or null if there's no such shader, or the game isn't mounted here.</summary>
	internal SoundEvent FindSound( string shader ) =>
		!string.IsNullOrWhiteSpace( shader ) && Decls is not null && Decls.Sounds.ContainsKey( shader.Trim().ToLowerInvariant() )
			? GameResource.Load<SoundEvent>( $"mount://{Ident}/{SoundPath( shader.Trim() )}" )
			: null;

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Frames, float Rate)> animationLengths = new();

	/// <summary>How many frames an md5anim has and how many it plays a second, from its header, or nothing if it's missing.</summary>
	internal (int Frames, float Rate) AnimationLength( string path ) => animationLengths.GetOrAdd( path, x =>
	{
		if ( !Files.Has( x ) )
			return default;
		var header = AnimationHeader( x );
		return (CountIn( header, "numFrames" ), CountIn( header, "frameRate" ));
	} );

	/// <summary>
	/// The start of an md5anim or md5camera, with its counts. They come after the command line it was exported with, which is
	/// up to 3 KB long for those of players in cutscenes.
	/// </summary>
	string AnimationHeader( string path )
	{
		var data = Files.Read( path );
		int counts = Math.Max( data.AsSpan().IndexOf( "numFrames"u8 ), 0 );
		return System.Text.Encoding.ASCII.GetString( data.AsSpan( counts, Math.Min( data.Length - counts, 256 ) ) );
	}

	static int CountIn( string header, string key ) =>
		System.Text.RegularExpressions.Regex.Match( header, $@"\b{key}\s+(\d+)" ) is { Success: true } m ? int.Parse( m.Groups[1].Value ) : 0;

	/// <summary>
	/// How many seconds a cutscene's md5camera runs, from its header, or 0 if it's missing (see <see cref="Doom3CameraAnim"/>).
	/// Whatever extension it's named with, its file has that one (d3xp gamex86.dll 0x1001f11d): a third are named <c>.camera</c>.
	/// </summary>
	internal float CameraLength( string path )
	{
		if ( string.IsNullOrEmpty( path ) || !Files.Has( path = System.IO.Path.ChangeExtension( path, "md5camera" ) ) )
			return 0;
		var header = AnimationHeader( path );
		return Doom3CameraAnim.LengthOf( CountIn( header, "numFrames" ), CountIn( header, "numCuts" ), CountIn( header, "frameRate" ) );
	}

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> sequences = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// What the sequences of a mesh's model are called, by the paths of their animations, or null while its model hasn't
	/// been loaded: every declaration with the mesh has its animations in it, and two can have one of the same name.
	/// </summary>
	internal IReadOnlyDictionary<string, string> SequencesOf( string mesh ) => mesh is null ? null : sequences.GetValueOrDefault( mesh );

	internal void SetSequences( string mesh, IReadOnlyDictionary<string, string> names ) => sequences[mesh] = names;

	/// <summary>Animations that were read and are still used: a model and what animates it (<see cref="ActorModel"/>) read the same ones.</summary>
	readonly System.Collections.Concurrent.ConcurrentDictionary<string, WeakReference<Md5Anim>> animations = new();

	/// <summary>The models of characters and monsters that are animated now.</summary>
	internal ActorModel.Cache Actors { get; private set; } = new();

	/// <summary>An animation that fits a skeleton, or null if there's none.</summary>
	internal Md5Anim ReadAnimation( string path, Md5Mesh mesh )
	{
		if ( !Files.Has( path ) )
			return null;

		try
		{
			if ( !animations.TryGetValue( path, out var weak ) || !weak.TryGetTarget( out var read ) )
				animations[path] = new( read = new Md5Anim( Files.ReadText( path ) ) );
			bool fits = read.Joints.Count == mesh.Joints.Count && read.Joints.Select( x => x.Parent ).SequenceEqual( mesh.Joints.Select( x => x.Parent ) );
			return fits && read.FrameCount > 0 ? read : null;
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			Log.Warning( $"Can't load {path}: {ex.Message}" );
			return null;
		}
	}

	readonly Dictionary<string, WeaponDescription> weapons = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, ProjectileDescription> projectiles = new( StringComparer.OrdinalIgnoreCase );
	Dictionary<string, int> ammoLimits;

	internal static string WeaponPath( string name ) => $"entities/weapons/{name.ToLowerInvariant()}.prefab";
	internal static string AmmoPrefabPath( string name ) => $"entities/ammo/{name.ToLowerInvariant()}.prefab";
	internal static string AmmoPath( string type ) => $"ammo/{type.ToLowerInvariant()}.ammo";

	/// <summary>A weapon by its entityDef, or null if it isn't one that's implemented.</summary>
	internal WeaponDescription FindWeapon( string name ) => name is not null && weapons.TryGetValue( name, out var weapon ) ? weapon : null;

	/// <summary>The meshes that weapons are held by in third person (the mesh of each weapon's <c>model_world</c>).</summary>
	HashSet<string> weaponWorldMeshes;

	/// <summary>
	/// Whether a skinned mesh is a weapon's world model, whose <c>deform sprite</c> and <c>deform tube</c> surfaces (the muzzle
	/// flash) are drawn by <see cref="SpriteJoints"/> rather than with the skinned mesh.
	/// </summary>
	internal bool IsWeaponWorldMesh( string path )
	{
		var set = weaponWorldMeshes;
		if ( set is null )
		{
			set = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var weapon in weapons.Values )
			{
				if ( Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is { } decl && Decls.Resolve( decl ).Mesh is { } mesh )
					set.Add( mesh );
			}
			// Kept only once the weapons are read (AddWeapons), so a load before then can't fix it empty.
			if ( weapons.Count > 0 )
				weaponWorldMeshes = set;
		}
		return path is not null && set.Contains( path );
	}

	/// <summary>Whether a surface is drawn turned toward the viewer (<c>deform sprite</c> or <c>deform tube</c>).</summary>
	internal static bool FacesViewer( MaterialDecl decl ) => decl?.Deform is DeformKind.Sprite or DeformKind.Tube;

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<(string Joint, Model Model)>> spriteJoints = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// A skinned mesh's surfaces that face the viewer, as models without a skeleton, one per joint, each in the space of
	/// the joint that moves it (the joint that moves most of its corners the most), to be drawn on that joint as the game
	/// draws them (turned toward the viewer every frame), which a skinned mesh can't do (see MeshBuilder.AddSurface). The
	/// game draws a weapon's world-model muzzle flash this way: <c>deform sprite</c> (and <c>deform tube</c>) on the skinned
	/// world mesh. Empty if it has none.
	/// </summary>
	internal IReadOnlyList<(string Joint, Model Model)> SpriteJoints( string path ) => spriteJoints.GetOrAdd( path, x =>
	{
		var found = new List<(string Joint, Model Model)>();
		if ( !Files.Has( x ) )
			return found;
		Md5Mesh mesh;
		try
		{
			mesh = new Md5Mesh( Files.ReadText( x ) );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			return found;
		}
		var byJoint = new Dictionary<int, List<Surface3D>>();
		foreach ( var surface in mesh.Surfaces )
		{
			if ( surface.Weights is not { } weights || !FacesViewer( Decls.FindMaterial( surface.Material ) ) || surface.Positions.Length == 0 )
				continue;
			int joint = weights.Where( w => w.Length > 0 ).Select( w => w.MaxBy( y => y.Weight ).Joint ).GroupBy( j => j ).MaxBy( g => g.Count() )?.Key ?? 0;
			var pose = mesh.Joints[joint].Pose;
			var local = new Surface3D
			{
				Material = surface.Material,
				Positions = surface.Positions.Select( p => pose.PointToLocal( p ) ).ToArray(),
				TexCoords = surface.TexCoords,
				Indices = surface.Indices,
				Colors = surface.Colors,
			};
			if ( !byJoint.TryGetValue( joint, out var list ) )
				byJoint[joint] = list = [];
			list.Add( local );
		}
		foreach ( var (joint, surfaces) in byJoint )
		{
			var name = mesh.Joints[joint].Name;
			var builder = Model.Builder.WithName( $"{x}#sprites_{name}" );
			var meshes = new MeshBuilder( this, builder, hasTraces: false, hasGroupsWithoutLast: false );
			meshes.Add( surfaces, _ => [] );
			if ( !meshes.Materials.Any() )
				continue;
			var model = builder.Create();
			Dependencies.Keep( model, meshes.Materials );
			found.Add( (name, model) );
		}
		return found;
	} );

	readonly System.Collections.Concurrent.ConcurrentDictionary<(string Mesh, SkinDecl Skin), IReadOnlyList<GuiScreenSurface>> guiScreens = new();

	/// <summary>
	/// A skinned mesh's GUI surfaces (materials with <c>guiSurf</c>), each with the joint that moves it and where its GUI's
	/// 640 by 480 is in that joint's space (<c>MapBuilder.GuiPlacement</c>, Doom3.exe 0x4c7060), from the mesh's bind pose.
	/// The weapons' view models have them: <c>guiSurf entity</c> shows the weapon's <c>gui</c>, a file the material's own
	/// (the PDA's genericmap.gui). Every GUI surface of the game's skinned meshes is a quad moved by one joint. Empty if none.
	/// </summary>
	/// <param name="path">The mesh's file.</param>
	/// <param name="skin">The skin it's drawn with, whose materials count, or null.</param>
	internal IReadOnlyList<GuiScreenSurface> GuiScreens( string path, SkinDecl skin = null ) => guiScreens.GetOrAdd( (path?.ToLowerInvariant(), skin), x =>
	{
		var found = new List<GuiScreenSurface>();
		if ( string.IsNullOrEmpty( x.Mesh ) || !Files.Has( x.Mesh ) )
			return found;
		Md5Mesh mesh;
		try
		{
			mesh = new Md5Mesh( Files.ReadText( x.Mesh ) );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			return found;
		}
		foreach ( var surface in mesh.Surfaces )
		{
			var material = x.Skin is null ? surface.Material : ModelSkins.Map( x.Skin, surface.Material );
			if ( surface.Weights is not { } weights || Decls.FindMaterial( material ) is not { IsGui: true } decl || surface.Positions.Length == 0 )
				continue;
			int joint = weights.Where( w => w.Length > 0 ).Select( w => w.MaxBy( y => y.Weight ).Joint ).GroupBy( j => j ).MaxBy( g => g.Count() )?.Key ?? 0;
			var pose = mesh.Joints[joint].Pose;
			var local = new Surface3D
			{
				Material = surface.Material,
				Positions = surface.Positions.Select( p => pose.PointToLocal( p ) ).ToArray(),
				TexCoords = surface.TexCoords,
				Indices = surface.Indices,
			};
			if ( MapBuilder.GuiPlacement( local ) is { } placement )
				found.Add( new GuiScreenSurface( mesh.Joints[joint].Name, decl.GuiSurf, placement ) );
		}
		return found;
	} );

	/// <summary>A projectile by its entityDef, or null if there's none, or the game isn't mounted here.</summary>
	internal ProjectileDescription FindProjectile( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) || Decls is null )
			return null;
		if ( !projectiles.TryGetValue( name, out var projectile ) )
			projectiles[name] = projectile = WeaponDecls.ReadProjectile( Decls, name );
		return projectile;
	}

	readonly Dictionary<string, DamageDescription> damages = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>A damageDef by its name, or null if there's none.</summary>
	internal DamageDescription FindDamage( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) || Decls is null )
			return null;
		if ( !damages.TryGetValue( name, out var damage ) )
			damages[name] = damage = WeaponDecls.ReadDamage( Decls, name );
		return damage;
	}

	/// <summary>Every kind of ammo players carry (the <c>max_ammo_</c> keys of the player's entityDef).</summary>
	internal IEnumerable<BaseAmmoResource> AmmoTypes() => AmmoNames.Select( FindAmmo ).Where( x => x is not null );

	/// <summary>The names of those (<c>ammo_shells</c>).</summary>
	internal IEnumerable<string> AmmoNames => ammoLimits?.Keys ?? Enumerable.Empty<string>();

	/// <summary>A kind of ammo, made for it, or null if it isn't one.</summary>
	internal BaseAmmoResource FindAmmo( string type ) =>
		string.IsNullOrWhiteSpace( type ) || ammoLimits?.ContainsKey( type ) != true ? null
			: SharedAmmo( type ) ?? GameResource.Load<BaseAmmoResource>( $"mount://{Ident}/{AmmoPath( type )}" );

	/// <summary>
	/// The same kind of ammo of the game this one is built on, if that's mounted and has it: null here. See
	/// <see cref="ResurrectionOfEvilMount"/>.
	/// </summary>
	protected virtual BaseAmmoResource SharedAmmo( string type ) => null;

	/// <summary>Added to twice a weapon's slot for its place in the inventory (see <see cref="Doom3Weapon"/>'s Configure): 0 here.</summary>
	internal virtual int SlotOrderTieBreak => 0;

	void AddWeapons( MountContext context )
	{
		weapons.Clear();
		weaponWorldMeshes = null;
		spriteJoints.Clear();
		guiScreens.Clear();
		projectiles.Clear();
		damages.Clear();
		var slots = WeaponDecls.ReadSlots( Decls );
		string ReadScript( string path ) => Files.Has( path ) ? Files.ReadText( path ) : null;
		foreach ( var entity in WeaponDecls.Find( Decls ) )
		{
			var weapon = WeaponDecls.Read( Decls, entity, slots, ReadScript );
			weapon = weapon with { Title = Localize( weapon.Title ) };
			weapons[weapon.Name] = weapon;
			if ( weapon.Projectile is not null )
				projectiles[weapon.Projectile.Name] = weapon.Projectile;
		}

		bool OwnEntity( string name ) => IsOwn( Decls.EntitySources.GetValueOrDefault( name.ToLowerInvariant() ) );

		ammoLimits = WeaponDecls.ReadAmmoLimits( Decls );
		var names = Decls.Entities.GetValueOrDefault( "ammo_names" );
		// The limits are the player's (see WeaponDecls.ReadAmmoLimits), so they're this game's own if its player is.
		bool ownAmmo = OwnEntity( "player_doommarine" );
		foreach ( var (type, limit) in ammoLimits )
		{
			var title = Localize( names is null ? null : Decls.ValueOf( names, type ) ) ?? type;
			Add( context, ResourceType.GameResource, AmmoPath( type ), () => new AmmoLoader( title, limit ), ownAmmo );
		}

		// Those that aren't listed don't have the spawn menu's tags either: it finds prefabs by tag alone.
		foreach ( var weapon in weapons.Values )
		{
			bool own = OwnEntity( weapon.Name );
			Add( context, ResourceType.PrefabFile, WeaponPath( weapon.Name ), () => own ? new WeaponPrefabLoader( weapon ) { Tags = { "weapon" } } : new WeaponPrefabLoader( weapon ), own );
		}

		// Items that give nothing but ammo.
		foreach ( var entity in Decls.Entities.Values.Where( x => Decls.ValueOf( x, "spawnclass" ) == "idItem" && Decls.ValueOf( x, "inv_weapon" ) is null && GivesOneAmmo( x ) ) )
		{
			var ammo = entity.Values.Keys.Where( x => x.StartsWith( "inv_ammo_", StringComparison.OrdinalIgnoreCase ) ).Select( x => (Type: x["inv_".Length..], Key: x) )
				.FirstOrDefault( x => ammoLimits.ContainsKey( x.Type ) );
			if ( ammo.Type is null || Decls.ValueOf( entity, "model" ) is not { Length: > 0 } model )
				continue;
			int amount = (int)(Lexer.TryParse( Decls.ValueOf( entity, ammo.Key ) ?? "", out float value ) ? value : 0);
			var title = Localize( Decls.ValueOf( entity, "inv_name" ) ) ?? entity.Name;
			var sound = Decls.ValueOf( entity, "snd_acquire" );
			bool own = OwnEntity( entity.Name );
			Add( context, ResourceType.PrefabFile, AmmoPrefabPath( entity.Name ), () =>
			{
				var loader = new AmmoPrefabLoader( title, GameFiles.Normalize( model ), ammo.Type, amount, sound );
				if ( own )
					loader.Tags.Add( "ammo" );
				return loader;
			}, own );
		}
	}

	/// <summary>The monsters for the spawn menu, which finds them by their tag; the other game's are listed by that game.</summary>
	void AddMonsters( MountContext context )
	{
		foreach ( var entity in Decls.Entities.Values.Where( x => IsOwn( Decls.EntitySources.GetValueOrDefault( x.Name.ToLowerInvariant() ) ) && MonsterPrefabLoader.IsListed( this, x ) ) )
			context.Add( ResourceType.PrefabFile, MonsterPrefabLoader.PathOf( entity.Name ), new MonsterPrefabLoader( entity.Name ) { Tags = { "npc" } } );
	}

	/// <summary>The prefab that an entity of the map is, if it's an item that's made into one: its path in the mount, or null.</summary>
	internal string FindItemPrefab( string className )
	{
		if ( weapons.ContainsKey( className ) )
			return WeaponPath( className );
		return ammoLimits is not null && Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is { } entity
			&& Decls.ValueOf( entity, "spawnclass" ) == "idItem" && Decls.ValueOf( entity, "inv_weapon" ) is null
			&& entity.Values.Keys.Any( x => x.StartsWith( "inv_ammo_", StringComparison.OrdinalIgnoreCase ) && ammoLimits.ContainsKey( x["inv_".Length..] ) )
			&& GivesOneAmmo( entity ) && Decls.ValueOf( entity, "model" ) is { Length: > 0 }
			? AmmoPrefabPath( className ) : null;
	}

	/// <summary>The prefab of the weapon that something a monster drops is (<c>moveable_item_pistol</c>), as its path in the mount, or null if it's none.</summary>
	internal string FindDroppedWeapon( string className ) =>
		Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is { } entity && Decls.ValueOf( entity, "spawnclass" ) == "idMoveableItem"
			&& Decls.ValueOf( entity, "inv_weapon" ) is { Length: > 0 } weapon && weapons.ContainsKey( weapon ) ? WeaponPath( weapon ) : null;

	/// <summary>
	/// Whether an item gives one ammo type and nothing else, so the mount's ammo prefab of it gives what it does. Others
	/// (backpacks, whose amounts each map entity sets, and anything with health, armor or air) are map entities with
	/// <see cref="Doom3Item"/>.
	/// </summary>
	bool GivesOneAmmo( EntityDecl entity )
	{
		int ammo = 0;
		foreach ( var key in Decls.KeysOf( entity ) )
		{
			if ( !key.StartsWith( "inv_", StringComparison.OrdinalIgnoreCase ) )
				continue;
			switch ( PlayerItems.StatOf( key[4..] ) )
			{
				case PlayerItems.Stat.Ammo:
					ammo++;
					break;
				case PlayerItems.Stat.Health or PlayerItems.Stat.Armor or PlayerItems.Stat.Air:
					return false;
			}
		}
		return ammo == 1;
	}

	Dictionary<string, string> strings;

	/// <summary>The game's text for a name that stands in for it (<c>#str_</c>), or the text itself if it isn't one.</summary>
	internal string Localize( string text ) =>
		text?.StartsWith( '#' ) == true && Files is not null ? (strings ??= ReadStrings()).GetValueOrDefault( text, text ) : text;

	/// <summary>
	/// An entity as the game spawns it: every value of its spawnArgs that starts with <c>#str_</c> is replaced by its text,
	/// whatever the key (base gamex86.dll 0x1001d580, whose only call is in idEntity::Spawn, 0x10023bcf, before the name, the
	/// targets and the GUIs' parms are read; Resurrection of Evil's 0x10020930 and 0x100316d6). Maps name script functions and
	/// info_locations that way too. A name without a text stays, and so does what scripts set later (setKey).
	/// </summary>
	internal MapEntity Localize( MapEntity entity )
	{
		if ( !entity.Values.Values.Any( IsStringName ) )
			return entity;
		return new MapEntity( entity.Values.ToDictionary( x => x.Key, x => IsStringName( x.Value ) ? Localize( x.Value ) : x.Value, StringComparer.OrdinalIgnoreCase ) );

		static bool IsStringName( string value ) => value.StartsWith( "#str_", StringComparison.Ordinal );
	}

	/// <summary>A key that an entity gets from its entityDef, which is one of its spawnArgs as well (see <see cref="Localize(MapEntity)"/>).</summary>
	internal string SpawnArgOf( EntityDecl def, string key ) => Localize( Decls.ValueOf( def, key ) );

	/// <summary>
	/// The game's text in English, by the names that stand in for it: every <c>strings/*.lang</c> whose name starts with the
	/// language, in name order. Doom3.exe lists <c>strings</c> for <c>.lang</c> files, sorted (0x422588), and goes by the
	/// names against <c>sys_lang</c> (0x420c50; read far enough to see the names cut and compared, not every branch);
	/// <c>strings/english%.3i.lang</c> is only the localizeGuis command's. Resurrection of Evil ships <c>english001.lang</c>
	/// and <c>englishctf.lang</c> (its CTF maps' titles, <c>#str_11600</c> and on), which share no name with base's
	/// <c>english.lang</c>, so which would win doesn't arise.
	/// </summary>
	Dictionary<string, string> ReadStrings()
	{
		var strings = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var files = Files.Paths.Where( x => x.StartsWith( "strings/english", StringComparison.OrdinalIgnoreCase ) && x.EndsWith( ".lang", StringComparison.OrdinalIgnoreCase ) && x.IndexOf( '/', "strings/".Length ) < 0 )
			.Distinct( StringComparer.OrdinalIgnoreCase ).Order( StringComparer.OrdinalIgnoreCase );
		foreach ( var path in files )
		{
			var scanner = new Scanner( Files.Read( path ) );
			scanner.Expect( '{' );
			while ( !scanner.AtEnd && !scanner.TryTake( '}' ) )
				strings.TryAdd( scanner.Next(), scanner.Next() );
		}
		return strings;
	}

	readonly List<string> mapScenes = [];

	/// <summary>
	/// Loads the scenes that the game's maps are opened by, though not the maps in them. Sandbox's save system only finds
	/// a save's scene if it's loaded already, so without this a save made on a map opened by itself could be loaded from
	/// that map alone. Those already loaded cost next to nothing.
	/// </summary>
	internal void LoadMapScenes()
	{
		using var profile = Sandbox.Diagnostics.ProfileScope.Open( "IdTech4Mount.LoadMapScenes" );
		foreach ( var path in mapScenes )
			SceneFile.Load( path );
	}

	void AddMaps( MountContext context )
	{
		foreach ( var path in Files.Paths.Where( x => x.StartsWith( "maps/" ) && x.EndsWith( ".proc" ) ) )
		{
			var name = path["maps/".Length..^".proc".Length];
			if ( !Files.Has( $"maps/{name}.map" ) )
				continue;

			var decl = Decls.Maps.GetValueOrDefault( name );
			var title = decl is null ? null : Decls.ValueOf( decl, "devname" ) ?? Decls.ValueOf( decl, "name" );
			title = Localize( title );
			// Those that aren't played: tests, and what holds the model of the PDA. Also those of the game this one is a mod of
			// (Resurrection of Evil's mount has base's maps), which that game's mount lists; they still
			// load by path.
			var flags = decl is null || Files.ArchiveOf( path ) < ownArchives ? ResourceFlags.DeveloperOnly : default;
			context.Add( ResourceType.Scene, $"maps/{name}", new MapSceneLoader( name, title ) { Flags = flags } );
			mapScenes.Add( $"mount://{Ident}/maps/{name}.scene" );
		}
	}

	/// <summary>The texture of an image, or null if the game doesn't have it.</summary>
	internal Texture FindTexture( ImageProgram image )
	{
		if ( programs.TryGetValue( image, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		if ( image.IsFile && !textures.Contains( image.Name ) )
			return null;

		var texture = CreateTexture( image.IsFile ? $"mount://{Ident}/{image.Name}.vtex" : null, image );
		// Its first image is better than none.
		if ( !image.IsFile )
			texture ??= FindTexture( image.Arguments[0] );
		if ( texture is not null )
			programs[image] = new WeakReference<Texture>( texture );
		return texture;
	}

	/// <summary>
	/// The texture of an image for a material to draw, or null if the game doesn't have it. Only the mips that draws ask for
	/// are in memory (see <see cref="TextureBuilder.CreateStreamed"/>).
	/// </summary>
	/// <remarks>
	/// Only a material's draws ask. What's read by its bindless index alone (the images of lights and fog) or drawn by a GUI
	/// would shrink to its smallest mips after 30 s, so that comes from <see cref="FindTexture"/>. The two are named apart,
	/// since a texture's loader has to find its own by its path.
	/// </remarks>
	internal Texture FindStreamedTexture( ImageProgram image )
	{
		if ( streamed.TryGetValue( image, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		if ( FindImage( image ) is not { } pixels )
			// Its first image is better than none.
			return image.IsFile ? null : FindStreamedTexture( image.Arguments[0] );

		var texture = TextureBuilder.CreateStreamed( $"{Ident}/{image}@streamed", pixels,
			() => image.Run( x => TextureBuilder.Read( Files ?? throw new ObjectDisposedException( Ident ), x ) ) );
		streamed[image] = new WeakReference<Texture>( texture );
		return texture;
	}

	/// <summary>The pixels of an image (RGBA, top row first, as textures are made from them), or null if the game doesn't have it.</summary>
	internal Image FindImage( ImageProgram image )
	{
		if ( image.IsFile && !textures.Contains( image.Name ) )
			return null;
		try
		{
			return image.Run( x => TextureBuilder.Read( Files, x ) );
		}
		catch ( InvalidDataException ex )
		{
			Log.Warning( $"Can't load {image}: {ex.Message}" );
			return null;
		}
	}

	internal Texture CreateTexture( string name, ImageProgram image )
	{
		try
		{
			return image.Run( x => TextureBuilder.Read( Files, x ) ) is { } result ? TextureBuilder.Create( name ?? $"{Ident}/{image}", result ) : null;
		}
		catch ( InvalidDataException ex )
		{
			Log.Warning( $"Can't load {image}: {ex.Message}" );
			return null;
		}
	}

	readonly Dictionary<(ImageProgram, bool, int), WeakReference<Texture>> particleTextures = [];

	/// <summary>
	/// The image of a particle stage that the engine's sprites draw, mirrored left to right: the game's quads run the
	/// image's s from the view's right to its left (Doom3.exe 0x43d4e4: the first corner, s 0, is origin - left + up), the
	/// sprites' from left to right (SpriteBatchSceneObject's quad, with the billboard's up pointing down the screen). An added
	/// stage (<c>gl_one, gl_one</c>) ignores the image's alpha in the game, while the sprites' additive blend multiplies by
	/// it, so its copy has alpha 1 throughout. Its colour is stored so that the sprites' sampling (which turns it linear as
	/// sRGB, a power of 2.2) gives the game's values raised to <paramref name="exponent"/> (2.2: as stored).
	/// </summary>
	internal Texture FindParticleTexture( ImageProgram image, bool opaqueAlpha, float exponent = 2.2f )
	{
		int exponentKey = (int)MathF.Round( exponent * 100 );
		if ( particleTextures.TryGetValue( (image, opaqueAlpha, exponentKey), out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		try
		{
			if ( image.Run( x => TextureBuilder.Read( Files, x ) ) is not { } result )
				return null;
			var source = result.Pixels;
			var pixels = new byte[source.Length];
			var encode = new byte[256];
			for ( int i = 0; i < 256; i++ )
				encode[i] = exponentKey == 220 ? (byte)i : (byte)Math.Clamp( (int)MathF.Round( MathF.Pow( i / 255f, exponent / 2.2f ) * 255 ), 0, 255 );
			int w = result.Width;
			for ( int y = 0; y < result.Height; y++ )
			{
				for ( int x = 0; x < w; x++ )
				{
					int from = (y * w + x) * 4, to = (y * w + (w - 1 - x)) * 4;
					pixels[to] = encode[source[from]];
					pixels[to + 1] = encode[source[from + 1]];
					pixels[to + 2] = encode[source[from + 2]];
					pixels[to + 3] = opaqueAlpha ? (byte)255 : source[from + 3];
				}
			}
			var texture = TextureBuilder.Create( $"{Ident}/{image}@prt{(opaqueAlpha ? "add" : "blend")}{exponentKey}", result with { Pixels = pixels } );
			particleTextures[(image, opaqueAlpha, exponentKey)] = new WeakReference<Texture>( texture );
			return texture;
		}
		catch ( InvalidDataException ex )
		{
			Log.Warning( $"Can't load {image}: {ex.Message}" );
			return null;
		}
	}

	/// <summary>The texture of a cube, or null if the game doesn't have it.</summary>
	/// <param name="path">What the paths of its faces start with.</param>
	/// <param name="isCamera">Whether they're named by where a camera points.</param>
	internal Texture FindCube( string path, bool isCamera )
	{
		if ( cubes.TryGetValue( path, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		var texture = TextureBuilder.CreateCube( $"{Ident}/{path}", x => TextureBuilder.Read( Files, x ), path, isCamera );
		if ( texture is not null )
			cubes[path] = new WeakReference<Texture>( texture );
		return texture;
	}

	/// <summary>The material by a name that a model gives it, or null if nothing's seen of it.</summary>
	internal Material FindMaterial( string name )
	{
		// Particles come from a surface with that deform. An unlit one is there only for them, but a lit one (lava, slime, a
		// body with embers) is seen itself too.
		if ( Decls.FindMaterial( name ) is not { IsInvisible: false, IsSky: false } decl || decl is { Deform: DeformKind.Particle, IsLit: false } )
			return null;
		return BuildMaterial( decl );
	}

	/// <summary>Where what's made of a material is drawn among the rest, lowest first, as the game sorts them.</summary>
	internal float SortOf( string name ) =>
		Decls.FindMaterial( name ) is { } decl && FindMaterial( name ) is { } material ? decl.SortOrder( material.GetFeature( "F_TRANSLUCENT" ) != 0 ) : 0;

	/// <summary>
	/// Whether what's made of a material is drawn after everything else, which is when the game copies the screen for
	/// what draws with it. Only what's drawn over what's behind it can be: the engine draws the rest first anyway.
	/// </summary>
	internal bool IsPostProcess( string name ) =>
		FindMaterial( name ) is { } material && material.GetFeature( "F_TRANSLUCENT" ) != 0 && SortOf( name ) >= MaterialDecl.PostProcessSort;

	/// <summary>
	/// Whether a map draws surfaces of a material after everything else, apart from the model that they're in. Sprites
	/// and tubes (heat haze is often a sprite) keep their deforms wherever they're moved to, since their vertices hold
	/// the way to their middles; other deforms are left where they were, by where they are in their own model.
	/// </summary>
	internal bool IsDrawnLast( string name ) =>
		Decls.FindMaterial( name ) is { Deform: DeformKind.None or DeformKind.Sprite or DeformKind.Tube } && IsPostProcess( name );

	/// <summary>
	/// The material for a declaration, which is shared by everything that uses it. Loading by path doesn't come back
	/// to the mount for materials, so they're all made here.
	/// </summary>
	internal Material BuildMaterial( MaterialDecl decl )
	{
		if ( builtMaterials.TryGetValue( decl.Name, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		var builder = new MaterialBuilder( this, decl ) { Globals = globals };
		bool readsGlobals = decl.HasGlobals;
		var material = builder.Build( $"mount://{Ident}/{decl.Name}.vmat", dynamic: readsGlobals );
		builtMaterials[decl.Name] = new WeakReference<Material>( material );
		if ( readsGlobals )
			globalMaterials.Add( (new WeakReference<Material>( material ), new WeakReference<Texture>( builder.Values ), decl) );
		return material;
	}

	/// <summary>The materials built that read a global parm, whose numbers follow <see cref="ApplyGlobals"/>.</summary>
	readonly List<(WeakReference<Material> Material, WeakReference<Texture> Values, MaterialDecl Decl)> globalMaterials = [];

	/// <summary>The global parms the materials were last written with.</summary>
	float[] globals;

	/// <summary>The global parms the materials were last written with (null for all 0), which new ones are built with too.</summary>
	internal IReadOnlyList<float> Globals => globals;

	/// <summary>
	/// The live materials (an entity's, a model's, or shared by a declaration: <see cref="LiveMaterial"/>) that read a
	/// global parm, whose numbers follow <see cref="ApplyGlobals"/> as the shared ones' do. Held weakly: what draws with
	/// one holds it.
	/// </summary>
	readonly List<WeakReference<LiveMaterial>> liveGlobalMaterials = [];

	/// <summary>Has a live material that reads a global parm written again when they change.</summary>
	internal void WatchGlobals( LiveMaterial live ) => liveGlobalMaterials.Add( new WeakReference<LiveMaterial>( live ) );

	/// <summary>How many materials built and still alive read a global parm, and the globals they were last written with (for <c>doom3_shader_parms</c>).</summary>
	internal string GlobalMaterialsInfo =>
		$"{globalMaterials.Count( x => x.Material.TryGetTarget( out var m ) && m.IsValid() )} materials and {liveGlobalMaterials.Count( x => x.TryGetTarget( out var l ) && l.Material is not null )} live ones that read global parms, written with [{string.Join( " ", (globals ?? []).Take( 8 ).Select( x => x.ToString( "0.###" ) ) )}]";

	/// <summary>
	/// New global parms (<c>sys.setShaderParm</c>, see <see cref="Doom3ScriptSystem.GlobalParms"/>): every material built
	/// that reads one gets its numbers written again, which changes nothing else of it (a <c>globalN</c> is an instruction
	/// holding its value). Materials are the mount's, shared by the scenes that use it, so a second scene with other global
	/// parms would share these (not a case the game has: it plays one map at a time).
	/// </summary>
	internal void ApplyGlobals( IReadOnlyList<float> values )
	{
		if ( globals is not null && values.SequenceEqual( globals ) )
			return;
		globals = values.ToArray();
		for ( int i = globalMaterials.Count - 1; i >= 0; i-- )
		{
			var (weakMaterial, weakValues, decl) = globalMaterials[i];
			if ( !weakMaterial.TryGetTarget( out var material ) || !material.IsValid() || !weakValues.TryGetTarget( out var texture ) || !texture.IsValid() )
			{
				globalMaterials.RemoveAt( i );
				continue;
			}
			var plan = new MaterialBuilder( this, decl ) { Globals = globals }.Plan();
			if ( plan.Width != texture.Width || plan.Height != texture.Height )
				continue;
			texture.Update<float>( plan.Texels );
			foreach ( var (name, value) in plan.Values )
				MaterialBuilder.SetValue( material, name, value );
		}
		for ( int i = liveGlobalMaterials.Count - 1; i >= 0; i-- )
		{
			if ( !liveGlobalMaterials[i].TryGetTarget( out var live ) || !live.ApplyGlobals( this ) )
				liveGlobalMaterials.RemoveAt( i );
		}
	}

	/// <summary>The cube that a sky is drawn with, or null if it isn't one that the engine can draw.</summary>
	static string SkyCube( MaterialDecl decl ) =>
		decl.Stages.FirstOrDefault( x => x.TexGen is TexGen.Skybox or TexGen.WobbleSky ) is { Cube: { } cube, IsCameraCube: true } ? cube : null;

	/// <summary>
	/// What a sky's stage colour makes of its cube, as the engine's sky tint: the game multiplies the texel by it in gamma
	/// (Mars City 1's <c>commoutside</c>, red, green and blue .75: dhewm3's sky is the texel times .75 to within 0.1 of
	/// 255), the tint multiplies linear colour, so each constant is raised to the mount's gamma. A colour that changes
	/// (parms, time) isn't followed: white.
	/// </summary>
	internal static Color SkyTint( MaterialDecl decl )
	{
		if ( decl.Stages.FirstOrDefault( x => x.TexGen is TexGen.Skybox or TexGen.WobbleSky ) is not { } stage || stage.Color.Take( 3 ).Any( x => !x.IsConstant ) )
			return Color.White;
		float Linear( Expression x ) => MathF.Pow( Math.Max( x.Initial, 0 ), 2.2f );
		return new Color( Linear( stage.Color[0] ), Linear( stage.Color[1] ), Linear( stage.Color[2] ) );
	}

	/// <summary>The material for a sky, or null if it isn't one that the engine can draw.</summary>
	internal Material BuildSky( MaterialDecl decl )
	{
		if ( builtMaterials.TryGetValue( decl.Name, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		if ( SkyCube( decl ) is not { } cube || FindCube( cube, true ) is not { } texture )
			return null;

		// By the shader's path: by its name alone it's the error shader until something else has loaded it.
		var material = Material.Create( $"mount://{Ident}/{decl.Name}.vmat", "shaders/sky.shader" );
		// The faces' bytes are the game's gamma colours. The shader's default format (HDR) reads its texture as linear,
		// which draws the sky pale (each texel shown as itself to the power 1/2.2); its 8-bit RGB format reads
		// it through the texture's sRGB view, so a texel is shown as the game shows it.
		material.SetFeature( "F_TEXTURE_FORMAT2", 1 );
		material.Set( "g_tSkyTexture", texture );
		material.Set( "SkyTexture", texture );
		Dependencies.Keep( material, [texture] );
		builtMaterials[decl.Name] = new WeakReference<Material>( material );
		return material;
	}

	/// <summary>For skins that hide parts of models.</summary>
	internal Material Invisible => invisible.IsValid() ? invisible : invisible = MaterialBuilder.BuildInvisible( $"{Ident}/invisible" );

	internal Texture FlatNormal => flatNormal.IsValid() ? flatNormal : flatNormal = Texture.Create( 1, 1 ).WithName( $"{Ident}/flat" ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();

	/// <summary>
	/// The game's <c>_noFalloff</c> light image: 64 by 16 and white but for its edges (from <c>Doom3.exe</c>). Per mount: one
	/// static for both would be named after whichever made it first and outlive both.
	/// </summary>
	internal Texture NoFalloffImage
	{
		get
		{
			if ( noFalloff.IsValid() )
				return noFalloff;
			var pixels = new byte[64 * 16 * 4];
			for ( int y = 1; y < 15; y++ )
				for ( int x = 1; x < 63; x++ )
					pixels.AsSpan( (y * 64 + x) * 4, 4 ).Fill( 255 );
			return noFalloff = Texture.Create( 64, 16 ).WithName( $"{Ident}/_noFalloff" ).WithData( pixels ).Finish();
		}
	}

	/// <summary>The game's <c>_black</c> image.</summary>
	internal Texture BlackImage => black.IsValid() ? black : black = Texture.Create( 1, 1 ).WithName( $"{Ident}/_black" ).WithData( new byte[] { 0, 0, 0, 255 } ).Finish();

	protected override void Shutdown()
	{
		Files?.Dispose();
		Files = null;
		Decls = null;
		guis = null;
		mapScenes.Clear();
		textures.Clear();
		materials.Clear();
		hidden = new( StringComparer.OrdinalIgnoreCase );
		programs.Clear();
		streamed.Clear();
		cubes.Clear();
		builtMaterials.Clear();
		weapons.Clear();
		projectiles.Clear();
		damages.Clear();
		animationLengths.Clear();
		animations.Clear();
		Actors = new();
		ammoLimits = null;
		strings = null;
		flatNormal = null;
		invisible = null;
		// The engine keeps the mount object for a remount (BaseGameMount: Shutdown "when the mount is disabled, refreshed,
		// removed"), so everything read from the old files goes too: the scripts (or the failure to compile them, which
		// would otherwise never be tried again), what maps and sounds cached, and the images and models made from them.
		// Nothing is disposed: a scene still open may draw them, and they go with their last reference.
		lock ( scriptsLock )
		{
			scripts = null;
			scriptsFailed = false;
		}
		lock ( mapBrushModels )
			mapBrushModels.Clear();
		implicitSounds.Clear();
		soundHeaders.Clear();
		soundRanges.Clear();
		particleTextures.Clear();
		globalMaterials.Clear();
		globals = null;
		spriteJoints.Clear();
		guiScreens.Clear();
		weaponWorldMeshes = null;
		Props = null;
		noFalloff = null;
		black = null;
		LiveMaterial.Forget( this );
		Doom3ParticleDraw.Forget();
		Doom3BeamDraw.Forget( this );
		Doom3Holds.Forget( this );
		Doom3Weapon.ForgetFiles();
	}
}
