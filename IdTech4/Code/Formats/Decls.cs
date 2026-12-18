namespace IdTech4.Formats;

/// <summary>
/// What a skin has in place of a model's own materials.
/// </summary>
public sealed record SkinDecl( string Name, IReadOnlyList<string> Models, IReadOnlyDictionary<string, string> Materials )
{
	public static SkinDecl Parse( string name, Lexer lexer )
	{
		var models = new List<string>();
		var materials = new Dictionary<string, string>();
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			if ( lexer.TryTake( "model" ) )
			{
				models.Add( GameFiles.Normalize( lexer.Next().Text ) );
				continue;
			}
			var from = DeclName.Normalize( lexer.Next().Text );
			materials.TryAdd( from, DeclName.Normalize( lexer.Next().Text ) );
		}
		return new SkinDecl( name, models, materials );
	}
}

/// <summary>
/// A model with a skeleton, along with what it's animated by.
/// </summary>
public sealed class ModelDecl
{
	public string Name { get; init; }

	/// <summary>The one that it's based on, if there is one.</summary>
	public string Parent { get; private set; }
	public string Mesh { get; private set; }
	public string Skin { get; private set; }
	public Vector3 Offset { get; private set; }

	/// <summary>Paths of animations by name. Names can have several, out of which one is chosen at random.</summary>
	public readonly List<(string Name, IReadOnlyList<string> Paths)> Animations = [];

	/// <summary>What happens on frames of animations, by their names.</summary>
	public readonly Dictionary<string, List<FrameCommand>> FrameCommands = new( StringComparer.OrdinalIgnoreCase );

	public static ModelDecl Parse( string name, Lexer lexer )
	{
		var model = new ModelDecl { Name = name };
		string last = null;
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			switch ( token.Text.ToLowerInvariant() )
			{
				case "inherit": model.Parent = DeclName.Normalize( lexer.Next().Text ); break;
				case "mesh": model.Mesh = GameFiles.Normalize( lexer.Next().Text ); break;
				case "skin": model.Skin = DeclName.Normalize( lexer.Next().Text ); break;
				case "offset": model.Offset = lexer.ReadVector3(); break;
				case "channel":
					lexer.Next();
					lexer.Expect( "(" );
					while ( !lexer.TryTake( ")" ) ) lexer.Next();
					break;
				case "anim":
				{
					var animation = lexer.Next().Text;
					var paths = new List<string> { GameFiles.Normalize( lexer.Next().Text ) };
					while ( lexer.TryTake( "," ) )
						paths.Add( GameFiles.Normalize( lexer.Next().Text ) );
					model.Animations.Add( (animation, paths) );
					last = animation;
					break;
				}
				// What happens on the frames of the animation before it.
				case "{":
					if ( last is null )
						lexer.SkipBlock();
					else
						model.FrameCommands[last] = FrameCommand.ParseBlock( lexer );
					break;
			}
		}
		return model;
	}
}

/// <summary>
/// Something that happens when an animation reaches a frame, such as <c>frame 1 sound_weapon player_pistol_fire</c>.
/// </summary>
/// <param name="Frame">Counted from 1.</param>
/// <param name="Command">Such as <c>sound_weapon</c>.</param>
/// <param name="Arguments">What's after the command on its line.</param>
public sealed record FrameCommand( int Frame, string Command, IReadOnlyList<string> Arguments )
{
	/// <summary>Read the commands of a block whose brace has been read, up to its end. Other settings in it are skipped.</summary>
	public static List<FrameCommand> ParseBlock( Lexer lexer )
	{
		var commands = new List<FrameCommand>();
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			if ( token.Is( "{" ) )
			{
				lexer.SkipBlock();
				continue;
			}
			if ( !token.Is( "frame" ) )
			{
				lexer.SkipLine();
				continue;
			}
			int frame = lexer.ReadInt();
			var command = lexer.IsSameLine ? lexer.Next().Text.ToLowerInvariant() : "";
			var arguments = new List<string>();
			while ( lexer.IsSameLine && !lexer.Peek.Is( "}" ) && !lexer.Peek.Is( "{" ) )
				arguments.Add( lexer.Next().Text );
			commands.Add( new FrameCommand( frame, command, arguments ) );
		}
		return commands;
	}
}

/// <summary>
/// The flags of a sound shader and of an entity's sound keys, with the game's values: Doom3.exe's
/// sound shader parser (0x4efc20) and the dll's spawnArg parser (gamex86.dll 0x1001d2a0) set the same bits.
/// </summary>
[Flags]
public enum SoundFlags
{
	None = 0,
	/// <summary>Heard only by the listener the emitter belongs to (<c>private</c>).</summary>
	Private = 1,
	/// <summary>Heard by every listener but the emitter's own (<c>antiPrivate</c>).</summary>
	AntiPrivate = 2,
	/// <summary>Distance goes straight to the listener, not through the map's portals (<c>no_occlusion</c>, and the <c>s_occlusion</c> key).</summary>
	NoOcclusion = 4,
	/// <summary>No distance attenuation, not placed (<c>global</c>, <c>s_global</c>).</summary>
	Global = 8,
	/// <summary>Attenuated by distance but not placed (<c>omnidirectional</c>, <c>s_omni</c>).</summary>
	Omni = 0x10,
	Looping = 0x20,
	/// <summary>Not started again while it plays on the emitter (<c>playonce</c>).</summary>
	PlayOnce = 0x40,
	/// <summary>Not clamped to full scale (<c>unclamped</c>, <c>s_unclamped</c>).</summary>
	Unclamped = 0x80,
	NoFlicker = 0x100,
	/// <summary>Not the same file as one the emitter plays already (<c>no_dups</c>).</summary>
	NoDups = 0x200,
}

/// <summary>
/// How a sound plays (six fields from +8 of a shader, Doom3.exe 0x4efc5c): distances in meters, volume in decibels. A
/// sound shader gives them all; an entity's <c>s_*</c> keys give the ones it overrides, 0 for those it doesn't (see
/// <see cref="Override"/>).
/// </summary>
public readonly record struct SoundParms( float MinDistance, float MaxDistance, float Volume, float Shakes, SoundFlags Flags, int SoundClass )
{
	/// <summary>
	/// An entity's parms over a shader's (Doom3.exe 0x4edb40): each of the distances, the volume, the shakes and the sound
	/// class that isn't 0 replaces the shader's, and the flags are joined. So a key of 0 can't override (s_volume 0 keeps the
	/// shader's volume).
	/// </summary>
	public SoundParms Override( SoundParms entity ) => new(
		entity.MinDistance != 0 ? entity.MinDistance : MinDistance,
		entity.MaxDistance != 0 ? entity.MaxDistance : MaxDistance,
		entity.Volume != 0 ? entity.Volume : Volume,
		entity.Shakes != 0 ? entity.Shakes : Shakes,
		Flags | entity.Flags,
		entity.SoundClass != 0 ? entity.SoundClass : SoundClass );
}

/// <summary>
/// A sound shader of <c>sound/*.sndshd</c>: the files that a sound is one of, and how it's played. Keywords and defaults from
/// Doom3.exe's parser (0x4efc20): minDistance 1, maxDistance 10, volume 1 dB unless given, <c>shakes</c> without a number is 1.
/// <c>reverb</c>, the speaker masks, <c>minSamples</c>, <c>ordered</c>, <c>plain</c> and <c>onDemand</c> change nothing the
/// mount does. A shader that names a file the game doesn't have as a declaration is generated from it with the same defaults
/// (0x773b68 "sound %s // IMPLICITLY GENERATED").
/// </summary>
public sealed record SoundShaderDecl( string Name, IReadOnlyList<string> Files )
{
	/// <summary>The most files a shader keeps (s_maxSoundsPerShader 0 means 32, 0x4efcc6).</summary>
	public const int MaxFiles = 32;

	/// <summary>In decibels.</summary>
	public float Volume { get; init; } = 1;

	/// <summary>How far away it's as loud as it gets, in meters (Doom3.exe compares it with positions times 0.0254).</summary>
	public float MinDistance { get; init; } = 1;

	/// <summary>How far away it can be heard at most, in meters.</summary>
	public float MaxDistance { get; init; } = 10;

	/// <summary>How much it shakes the view (a player effect, not done).</summary>
	public float Shakes { get; init; }

	/// <summary>The volume while a lead-in plays, in decibels; 0 for the shader's volume.</summary>
	public float LeadinVolume { get; init; }

	public SoundFlags Flags { get; init; }

	/// <summary>Which of the four sound classes it fades with (FadeSoundClasses, not used by maps).</summary>
	public int SoundClass { get; init; }

	/// <summary>What a broken light plays instead of it (<c>altSound</c>).</summary>
	public string AltSound { get; init; }

	/// <summary>A lead-in for each file by its index, played once before the file loops; null where there's none.</summary>
	public IReadOnlyList<string> Leadins { get; init; } = [];

	public bool IsLooping => (Flags & SoundFlags.Looping) != 0;

	/// <summary>Whether it's heard at the same volume wherever it is.</summary>
	public bool IsGlobal => (Flags & SoundFlags.Global) != 0;

	public SoundParms Parms => new( MinDistance, MaxDistance, Volume, Shakes, Flags, SoundClass );

	/// <summary>The shader the game makes for a name that's a sound file.</summary>
	public static SoundShaderDecl Implicit( string file ) => new( file, [GameFiles.Normalize( file )] );

	public static SoundShaderDecl Parse( string name, Lexer lexer )
	{
		var files = new List<string>();
		var leadins = new List<string>();
		float volume = 1, min = 1, max = 10, shakes = 0, leadinVolume = 0;
		int soundClass = 0;
		string alt = null;
		var flags = SoundFlags.None;
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			if ( token.Is( "{" ) )
			{
				lexer.SkipBlock();
				continue;
			}
			var text = token.Text.ToLowerInvariant();
			switch ( text )
			{
				case "volume": volume = lexer.ReadFloat(); break;
				case "mindistance": min = lexer.ReadFloat(); break;
				case "maxdistance": max = lexer.ReadFloat(); break;
				case "leadinvolume": leadinVolume = lexer.ReadFloat(); break;
				// A number is optional: without one it's 1 (0x4efe21).
				case "shakes":
					shakes = !lexer.AtEnd && (Lexer.TryParse( lexer.Peek.Text, out _ ) || lexer.Peek.Is( "-" )) ? lexer.ReadFloat() : 1;
					break;
				case "soundclass": soundClass = (int)lexer.ReadFloat(); break;
				case "altsound": alt = lexer.Next().Text; break;
				case "minsamples": lexer.ReadFloat(); break;
				case "description": lexer.Next(); break;
				case "looping": flags |= SoundFlags.Looping; break;
				case "global": flags |= SoundFlags.Global; break;
				case "omnidirectional": flags |= SoundFlags.Omni; break;
				case "unclamped": flags |= SoundFlags.Unclamped; break;
				case "no_occlusion": flags |= SoundFlags.NoOcclusion; break;
				case "private": flags |= SoundFlags.Private; break;
				case "antiprivate": flags |= SoundFlags.AntiPrivate; break;
				case "playonce": flags |= SoundFlags.PlayOnce; break;
				case "no_dups": flags |= SoundFlags.NoDups; break;
				case "no_flicker": flags |= SoundFlags.NoFlicker; break;
				case "leadin":
				{
					var file = lexer.Next().Text.ToLowerInvariant();
					// The nth lead-in goes with the nth file: the parser keeps two counts (0x4f0282 and 0x4f05e1).
					if ( leadins.Count < MaxFiles )
						leadins.Add( GameFiles.Normalize( file ) );
					break;
				}
				default:
					// Files are paths, which sound shaders list one to a line. The rest (reverb, the speaker masks, ordered,
					// plain, onDemand) is skipped with its line.
					if ( text.Contains( '/' ) && (text.EndsWith( ".wav" ) || text.EndsWith( ".ogg" )) )
					{
						if ( files.Count < MaxFiles )
							files.Add( GameFiles.Normalize( text ) );
					}
					else
						lexer.SkipLine();
					break;
			}
		}
		return new SoundShaderDecl( name, files )
		{
			Volume = volume,
			MinDistance = min,
			MaxDistance = max,
			Shakes = shakes,
			LeadinVolume = leadinVolume,
			Flags = flags,
			SoundClass = soundClass,
			AltSound = alt,
			Leadins = leadins,
		};
	}
}

/// <summary>
/// The settings of a kind of entity.
/// </summary>
public sealed record EntityDecl( string Name, IReadOnlyDictionary<string, string> Values )
{
	public static EntityDecl Parse( string name, Lexer lexer )
	{
		var values = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var key = lexer.Next();
			if ( !lexer.IsSameLine )
				continue;
			values[key.Text] = lexer.Next().Text;
		}
		return new EntityDecl( name, values );
	}
}

public static class DeclName
{
	/// <summary>Names of declarations can have extensions, which make no difference.</summary>
	public static string Normalize( string name ) => GameFiles.WithoutExtension( GameFiles.Normalize( name ) );
}

/// <summary>
/// Everything that a game declares, which is parsed once it's needed.
/// </summary>
public sealed class Decls
{
	readonly GameFiles files;
	readonly Dictionary<string, (string Path, int Start, int Length)> materialText = [];
	readonly Dictionary<string, MaterialDecl> materials = [];
	readonly Dictionary<string, Table> tables = [];
	readonly Dictionary<string, SkinDecl> skins = [];
	readonly Dictionary<string, ModelDecl> models = [];
	readonly Dictionary<string, EntityDecl> entities = [];
	readonly Dictionary<string, ArticulatedFigure> figures = [];
	readonly Dictionary<string, EntityDecl> maps = [];
	readonly Dictionary<string, SoundShaderDecl> sounds = [];
	readonly Dictionary<string, ParticleDecl> particles = [];
	readonly Dictionary<string, FxDecl> fxs = [];
	readonly List<string> errors = [];
	readonly Dictionary<string, string> materialSources = [], modelSources = [], entitySources = [], soundSources = [], particleSources = [];

	/// <summary>Particle systems by name, in lower case (without <c>.prt</c>).</summary>
	public IReadOnlyDictionary<string, ParticleDecl> Particles => particles;

	/// <summary>The file each particle decl that's kept is in, by its name.</summary>
	public IReadOnlyDictionary<string, string> ParticleSources => particleSources;

	/// <summary>A particle system by a name as entities give it (with or without <c>.prt</c>), or null.</summary>
	public ParticleDecl FindParticle( string name ) =>
		string.IsNullOrEmpty( name ) ? null : particles.GetValueOrDefault( GameFiles.WithoutExtension( GameFiles.Normalize( name ) ) );

	/// <summary>Fx decls (<c>fx/**/*.fx</c>) by name, lower case and without an extension.</summary>
	public IReadOnlyDictionary<string, FxDecl> Fxs => fxs;

	/// <summary>
	/// An fx decl by a name as entities and scripts give it, or null. Names are taken without their extension on both sides:
	/// dhewm3 gave a func_fx with <c>fx/sparks.fx</c> the decl <c>fx/sparks</c>, and fx/teleporter3.fx declares
	/// <c>fx/teleporter3.fx</c>.
	/// </summary>
	public FxDecl FindFx( string name ) =>
		string.IsNullOrWhiteSpace( name ) ? null : fxs.GetValueOrDefault( DeclName.Normalize( name ) );

	/// <summary>The file each material's definition that's kept (the first) is in, by the material's name.</summary>
	public IReadOnlyDictionary<string, string> MaterialSources => materialSources;

	/// <summary>The file each model decl that's kept is in, by its name.</summary>
	public IReadOnlyDictionary<string, string> ModelSources => modelSources;

	/// <summary>The file each entityDef that's kept is in, by its name.</summary>
	public IReadOnlyDictionary<string, string> EntitySources => entitySources;

	/// <summary>The file each sound shader that's kept is in, by its name.</summary>
	public IReadOnlyDictionary<string, string> SoundSources => soundSources;

	/// <summary>Sound shaders by name, in lower case.</summary>
	public IReadOnlyDictionary<string, SoundShaderDecl> Sounds => sounds;

	/// <summary>What the game says of its maps, by their paths without <c>maps/</c> or an extension.</summary>
	public IReadOnlyDictionary<string, EntityDecl> Maps => maps;

	public IReadOnlyDictionary<string, SkinDecl> Skins => skins;
	public IReadOnlyDictionary<string, ModelDecl> Models => models;
	public IReadOnlyDictionary<string, EntityDecl> Entities => entities;
	public IReadOnlyDictionary<string, ArticulatedFigure> Figures => figures;
	public IReadOnlyDictionary<string, MaterialDecl> Materials => materials;

	/// <summary>What couldn't be read.</summary>
	public IReadOnlyList<string> Errors => errors;

	/// <summary>How many were declared more than once.</summary>
	public int Duplicates { get; private set; }

	public Decls( GameFiles files )
	{
		this.files = files;

		// Those in other files can be used before they're declared.
		foreach ( var path in files.In( "materials", ".mtr" ) )
			ReadFile( path, "material", ( type, name, lexer ) =>
			{
				if ( type == "table" && !tables.ContainsKey( name ) ) tables[name] = Table.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "materials", ".mtr" ) )
			ReadFile( path, "material", ( type, name, lexer ) =>
			{
				if ( type == "material" && !Has( materials, name ) )
				{
					var material = MaterialDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) );
					AddMaterial( material );
					materialSources[material.Name] = path;
				}
				else if ( type == "skin" && !Has( skins, name ) ) skins[name] = SkinDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		// Particle files declare materials and tables of their own (particles/weapons.prt's muzzleSmokePuff), besides the
		// particle systems. The game reads every decl file for every type; the .mtr ones are kept first here.
		foreach ( var path in files.In( "particles", ".prt" ) )
			ReadFile( path, "particle", ( type, name, lexer ) =>
			{
				if ( type == "table" && !tables.ContainsKey( name ) ) tables[name] = Table.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "particles", ".prt" ) )
			ReadFile( path, "particle", ( type, name, lexer ) =>
			{
				if ( type == "material" && !Has( materials, name ) )
				{
					var material = MaterialDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) );
					AddMaterial( material );
					materialSources[material.Name] = path;
				}
				else if ( type == "particle" && !Has( particles, name ) )
				{
					particles[name] = ParticleDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) );
					particleSources[name] = path;
				}
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "skins", ".skin" ) )
			ReadFile( path, "skin", ( type, name, lexer ) =>
			{
				if ( type == "skin" && !Has( skins, name ) ) skins[name] = SkinDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "def", ".def" ) )
			ReadFile( path, "entitydef", ( type, name, lexer ) =>
			{
				if ( type == "model" && !Has( models, name ) ) { models[name] = ModelDecl.Parse( name, lexer ); modelSources[name] = path; }
				else if ( type == "entitydef" && !Has( entities, name ) ) { entities[name] = EntityDecl.Parse( name, lexer ); entitySources[name] = path; }
				else if ( type == "mapdef" && !Has( maps, name ) ) maps[name] = EntityDecl.Parse( name, lexer );
				// Particle systems in def files, after those of particles/: def/weapon_plasmagun.def's plasmaimpact (the plasma
				// gun's model_detonate, which dhewm3 draws where a bolt hits) and def/johnc.def's particleSurfaceParticle
				else if ( type == "particle" && !Has( particles, name ) ) { particles[name] = ParticleDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) ); particleSources[name] = path; }
				// Materials in def files, after those of materials/ and particles/: def/weapon_flashlight.def alone declares the
				// flashlight's light (lights/flashlight5, `rgb bathroomtable[ time * .05 ] * parm3`, falloff lights/flashoff,
				// which dhewm3's light dump shows on the flashlight) and its view model's beam, bulb and flares
				else if ( type == "material" && !Has( materials, name ) )
				{
					var material = MaterialDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) );
					AddMaterial( material );
					materialSources[material.Name] = path;
				}
				// Skins in def files, after those of materials/ and skins/: the flashlight's skin_on/skin_off (its script's
				// setSkin, which hides the beam, bulb and flares while it's off), the hand grenade's nade.skin, RoE's
				// artifact_normal.skin, and the maps' and monsters' (about 80 in all, two also declared elsewhere)
				else if ( type == "skin" && !Has( skins, name ) ) skins[name] = SkinDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "sound", ".sndshd" ) )
			ReadFile( path, "sound", ( type, name, lexer ) =>
			{
				if ( type == "sound" && !Has( sounds, name ) ) { sounds[name] = SoundShaderDecl.Parse( name, lexer ); soundSources[name] = path; }
				else Skip( lexer );
			} );
		foreach ( var path in files.InTree( "fx", ".fx" ) )
			ReadFile( path, "fx", ( type, name, lexer ) =>
			{
				var key = DeclName.Normalize( name );
				if ( type == "fx" && !Has( fxs, key ) ) fxs[key] = FxDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "af", ".af" ) )
			ReadFile( path, "articulatedfigure", ( type, name, lexer ) =>
			{
				if ( type == "articulatedfigure" && !Has( figures, name ) ) figures[name] = ArticulatedFigure.Parse( name, lexer );
				else Skip( lexer );
			} );
		// The PDA screen's contents: the base game declares them in newpdas/*.pda.
		foreach ( var path in files.In( "newpdas", ".pda" ) )
			ReadFile( path, "pda", ( type, name, lexer ) =>
			{
				if ( type == "pda" && !Has( pdas, name ) ) pdas[name] = PdaDecls.ParsePda( name, lexer );
				else if ( type == "email" && !Has( emails, name ) ) emails[name] = PdaDecls.ParseEmail( name, lexer );
				else if ( type == "audio" && !Has( audios, name ) ) audios[name] = PdaDecls.ParseAudio( name, lexer );
				else if ( type == "video" && !Has( videos, name ) ) videos[name] = PdaDecls.ParseVideo( name, lexer );
				else Skip( lexer );
			} );
	}

	readonly Dictionary<string, PdaDecl> pdas = [];
	readonly Dictionary<string, EmailDecl> emails = [];
	readonly Dictionary<string, AudioDecl> audios = [];
	readonly Dictionary<string, VideoDecl> videos = [];

	/// <summary>PDAs, emails, audio logs and video disks (<c>newpdas/*.pda</c>) by name in lower case.</summary>
	public IReadOnlyDictionary<string, PdaDecl> Pdas => pdas;
	public IReadOnlyDictionary<string, EmailDecl> Emails => emails;
	public IReadOnlyDictionary<string, AudioDecl> Audios => audios;
	public IReadOnlyDictionary<string, VideoDecl> Videos => videos;

	bool Has<T>( Dictionary<string, T> declared, string name )
	{
		if ( !declared.ContainsKey( name ) )
			return false;
		Duplicates++;
		return true;
	}

	static void Skip( Lexer lexer )
	{
		lexer.Expect( "{" );
		lexer.SkipBlock();
	}

	/// <summary>Read the declarations of a file. Those that don't say what they are have the file's own type.</summary>
	/// <remarks>
	/// Whatever one declaration (or one file) throws is put in <see cref="Errors"/> and the rest are read: any exception, not
	/// only the parse errors the readers throw on purpose, since one unexpected one (a number that doesn't parse, a key
	/// missing) would otherwise abort the whole mount.
	/// </remarks>
	void ReadFile( string path, string defaultType, Action<string, string, Lexer> read )
	{
		string text;
		List<(string[] Header, string Body)> decls;
		try
		{
			text = files.ReadText( path ).TrimEnd( '\0' );
			decls = SplitDecls( text ).ToList();
		}
		catch ( Exception ex )
		{
			errors.Add( $"{path}: {ex.Message}" );
			return;
		}
		foreach ( var (header, body) in decls )
		{
			var type = header.Length > 1 ? header[0].ToLowerInvariant() : defaultType;
			if ( header.Length == 0 )
				continue;
			var name = header[^1];
			try
			{
				read( type, type is "material" or "table" or "skin" ? DeclName.Normalize( name ) : name.ToLowerInvariant(), new Lexer( body ) );
			}
			catch ( Exception ex )
			{
				errors.Add( ex is InvalidDataException or IndexOutOfRangeException ? $"{path}: {name}: {ex.Message}" : $"{path}: {name}: {ex.GetType().Name}: {ex.Message}" );
			}
		}
	}

	/// <summary>Splits text up by its outermost braces, so that those that can't be read only affect themselves.</summary>
	static IEnumerable<(string[] Header, string Body)> SplitDecls( string text )
	{
		int headerStart = 0, bodyStart = 0, depth = 0;
		for ( int i = 0; i < text.Length; i++ )
		{
			char c = text[i];
			if ( c == '/' && i + 1 < text.Length && text[i + 1] == '/' )
			{
				while ( i < text.Length && text[i] != '\n' ) i++;
			}
			else if ( c == '/' && i + 1 < text.Length && text[i + 1] == '*' )
			{
				int end = text.IndexOf( "*/", i + 2, StringComparison.Ordinal );
				i = end < 0 ? text.Length : end + 1;
			}
			else if ( c == '"' )
			{
				for ( i++; i < text.Length && text[i] != '"'; i++ ) { }
			}
			else if ( c == '{' )
			{
				if ( depth++ == 0 ) bodyStart = i;
			}
			else if ( c == '}' && depth > 0 && --depth == 0 )
			{
				var header = new Lexer( text[headerStart..bodyStart] );
				var words = new List<string>();
				while ( !header.AtEnd ) words.Add( header.Next().Text );
				yield return (words.ToArray(), text[bodyStart..(i + 1)]);
				headerStart = i + 1;
			}
		}
	}

	public Table FindTable( string name ) => tables.GetValueOrDefault( name );

	/// <summary>
	/// What separates a material's name from the parms it's bound with, in the name of one that's bound with parms other
	/// than the defaults (see <see cref="WithParms"/>).
	/// </summary>
	const char ParmsMark = '@';
	const int ParmScale = 10000;

	/// <summary>Materials that read parms as they were declared, before any were bound in.</summary>
	readonly Dictionary<string, MaterialDecl> unbound = [];

	/// <summary>Materials bound with parms of their own, by their names with those parms.</summary>
	readonly Dictionary<string, MaterialDecl> bound = [];

	/// <summary>Keep a material, with the default parms bound in if it reads any.</summary>
	void AddMaterial( MaterialDecl material )
	{
		if ( material.HasParms )
		{
			unbound[material.Name] = material;
			material = material.Bind( material.Name, [] );
		}
		materials[material.Name] = material;
	}

	/// <summary>
	/// The name of a material as it is on something with these parms: its own if it reads none or they're the defaults,
	/// else its name with the parms after it, which <see cref="FindMaterial"/> binds them from.
	/// </summary>
	public string WithParms( string name, IReadOnlyList<float> parms )
	{
		var normal = DeclName.Normalize( name );
		if ( !unbound.ContainsKey( normal ) || parms.Select( ( x, i ) => x == Expression.DefaultParm( i ) ).All( x => x ) )
			return name;
		// In ten thousandths: names lose what's after a dot, as if it were an extension
		var text = string.Join( "_", parms.Select( x => ((int)MathF.Round( x * ParmScale )).ToString( System.Globalization.CultureInfo.InvariantCulture ) ) );
		return $"{normal}{ParmsMark}{text}";
	}

	/// <summary>
	/// A material by name, which can be that of an image if it wasn't declared, or one bound with parms of its own (see
	/// <see cref="WithParms"/>). Gives null if it's none of those.
	/// </summary>
	public MaterialDecl FindMaterial( string name )
	{
		int mark = name.IndexOf( ParmsMark );
		if ( mark >= 0 )
		{
			if ( bound.TryGetValue( name, out var known ) )
				return known;
			if ( !unbound.TryGetValue( DeclName.Normalize( name[..mark] ), out var declared ) )
				return FindMaterial( name[..mark] );
			// The parms after the mark are the mount's own (BoundName), but a name from elsewhere with an '@' in it mustn't throw:
			// one that isn't whole numbers is the declared material, unbound.
			var words = name[(mark + 1)..].Split( '_' );
			var parms = new float[words.Length];
			for ( int i = 0; i < words.Length; i++ )
			{
				if ( !int.TryParse( words[i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value ) )
					return FindMaterial( name[..mark] );
				parms[i] = value / (float)ParmScale;
			}
			return bound[name] = declared.Bind( name, parms );
		}

		name = DeclName.Normalize( name );
		if ( materials.TryGetValue( name, out var material ) )
			return material;
		return ImageProgram.FindFile( files, name ) is null ? null : MaterialDecl.Implicit( name );
	}

	/// <summary>
	/// A material as it was declared, still reading its parms (which GUIs give each frame), or null if it wasn't
	/// declared.
	/// </summary>
	public MaterialDecl FindDeclaredMaterial( string name )
	{
		name = DeclName.Normalize( name );
		return unbound.GetValueOrDefault( name ) ?? materials.GetValueOrDefault( name );
	}

	/// <summary>What a model has, including what it gets from those that it's based on.</summary>
	public (string Mesh, string Skin, Vector3 Offset, IReadOnlyList<(string Name, IReadOnlyList<string> Paths)> Animations) Resolve( ModelDecl model )
	{
		var chain = new List<ModelDecl>();
		for ( var next = model; next is not null && !chain.Contains( next ); next = next.Parent is null ? null : models.GetValueOrDefault( next.Parent ) )
			chain.Add( next );

		var animations = new Dictionary<string, (string, IReadOnlyList<string>)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var animation in Enumerable.Reverse( chain ).SelectMany( x => x.Animations ) )
			animations[animation.Name] = animation;
		return (chain.Select( x => x.Mesh ).FirstOrDefault( x => x is not null ),
			chain.Select( x => x.Skin ).FirstOrDefault( x => x is not null ),
			chain.Select( x => x.Offset ).FirstOrDefault( x => x != default ),
			animations.Values.ToArray());
	}

	/// <summary>One of an entity's settings, which can come from what it's based on. Gives null if it has none.</summary>
	public string ValueOf( EntityDecl entity, string key )
	{
		for ( int depth = 0; entity is not null && depth < 32; depth++ )
		{
			if ( entity.Values.TryGetValue( key, out var value ) )
				return value;
			entity = entity.Values.TryGetValue( "inherit", out var parent ) ? entities.GetValueOrDefault( parent.ToLowerInvariant() ) : null;
		}
		return null;
	}

	/// <summary>Every setting an entity has, its own and those of what it's based on, each once.</summary>
	public IEnumerable<string> KeysOf( EntityDecl entity )
	{
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		for ( int depth = 0; entity is not null && depth < 32; depth++ )
		{
			foreach ( var key in entity.Values.Keys )
				if ( seen.Add( key ) )
					yield return key;
			entity = entity.Values.TryGetValue( "inherit", out var parent ) ? entities.GetValueOrDefault( parent.ToLowerInvariant() ) : null;
		}
	}
}
