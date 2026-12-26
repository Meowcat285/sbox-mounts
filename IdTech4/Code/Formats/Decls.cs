using System.Text;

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

	/// <summary>How animations that set any flag play, by their names.</summary>
	public readonly Dictionary<string, AnimationFlags> Flags = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The animations it takes away from those it gets from its <see cref="Parent"/>, by name with or without the number.</summary>
	public readonly List<string> Removed = [];

	/// <summary>Which joints are animated apart (<c>torso</c>, <c>legs</c>, <c>head</c>, <c>eyelids</c>), as <see cref="JointList"/> reads them.</summary>
	public readonly List<(string Channel, string Joints)> Channels = [];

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
				case "remove": model.Removed.Add( lexer.Next().Text ); break;
				case "channel":
				{
					var channel = lexer.Next().Text;
					// Names with spaces between them, but none after what goes with the next name (gamex86.dll 0x100d6c46).
					var joints = new StringBuilder();
					lexer.Expect( "(" );
					while ( !lexer.TryTake( ")" ) )
					{
						var joint = lexer.Next().Text;
						joints.Append( joint );
						if ( joint is not ("*" or "-") )
							joints.Append( ' ' );
					}
					model.Channels.Add( (channel, joints.ToString()) );
					break;
				}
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
					{
						model.FrameCommands[last] = FrameCommand.ParseBlock( lexer, out var flags );
						model.Flags[last] = flags;
					}
					break;
			}
		}
		return model;
	}

	/// <summary>The name of an animation without the number that tells it from others of its kind (<c>pain2</c>: <c>pain</c>).</summary>
	public static string BaseName( string animation ) => animation.TrimEnd( '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' );
}

/// <summary>How an animation plays, with the game's values (gamex86.dll 0x100d20a2).</summary>
[Flags]
public enum AnimationFlags
{
	None = 0,
	/// <summary>Another channel going idle doesn't take the place of it.</summary>
	PreventIdleOverride = 1,
	/// <summary>Started as a cycle, it's somewhere in the middle.</summary>
	RandomCycleStart = 2,
	/// <summary>What plays it doesn't turn meanwhile.</summary>
	NoTurn = 4,
	/// <summary>It turns the model itself, which is turned along with its root joint.</summary>
	Turns = 8,
}

/// <summary>An animation of a model as it is after all that it's based on (see <see cref="Decls.ResolveActor"/>).</summary>
/// <param name="Name">Its full name.</param>
/// <param name="BaseName">Its name without the number at the end.</param>
/// <param name="Path">Its first file.</param>
/// <param name="Flags">How it plays.</param>
/// <param name="Commands">What happens on its frames, in their order.</param>
/// <param name="FarPath">The second file of one that turns, which turns further than the first; null for others. Of the two the mount only mixes how far they have turned.</param>
/// <param name="SidePaths">The other files of one that doesn't turn, which play along with the first and are mixed into it by scripts (<c>setSyncedAnimWeight</c>); null for one with no others.</param>
public sealed record ActorAnimation( string Name, string BaseName, string Path, AnimationFlags Flags, IReadOnlyList<FrameCommand> Commands, string FarPath = null,
	IReadOnlyList<string> SidePaths = null );

/// <summary>
/// Lists of joints as the game's model declarations and damage zones have them: names, each with <c>*</c> before it for
/// all that's under it too, and with <c>-</c> to take away what was listed before (gamex86.dll 0x100d5f30).
/// </summary>
public static class JointList
{
	/// <summary>The joints that a list stands for, in its order. Names that there are no joints for are skipped, as in the game.</summary>
	public static List<int> Read( string list, IReadOnlyList<Md5Joint> joints )
	{
		var found = new List<int>();
		foreach ( var word in list.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) )
		{
			bool takesAway = word.StartsWith( '-' );
			var name = takesAway ? word[1..] : word;
			bool hasChildren = name.StartsWith( '*' );
			if ( hasChildren )
				name = name[1..];
			int top = -1;
			for ( int i = 0; i < joints.Count && top < 0; i++ )
				if ( joints[i].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
					top = i;
			if ( top < 0 )
				continue;
			for ( int i = top; i < joints.Count; i++ )
			{
				if ( i != top && (!hasChildren || !IsUnder( i, top, joints )) )
					continue;
				if ( takesAway )
					found.Remove( i );
				else if ( !found.Contains( i ) )
					found.Add( i );
			}
		}
		return found;
	}

	static bool IsUnder( int joint, int above, IReadOnlyList<Md5Joint> joints )
	{
		for ( joint = joints[joint].Parent; joint >= 0; joint = joints[joint].Parent )
			if ( joint == above )
				return true;
		return false;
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
	/// <summary>Read the commands and flags of a block whose brace has been read, up to its end.</summary>
	public static List<FrameCommand> ParseBlock( Lexer lexer, out AnimationFlags flags )
	{
		flags = AnimationFlags.None;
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
				var flag = token.Text.ToLowerInvariant() switch
				{
					"prevent_idle_override" => AnimationFlags.PreventIdleOverride,
					"random_cycle_start" => AnimationFlags.RandomCycleStart,
					"ai_no_turn" => AnimationFlags.NoTurn,
					"anim_turn" => AnimationFlags.Turns,
					_ => AnimationFlags.None,
				};
				flags |= flag;
				if ( flag == AnimationFlags.None )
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
/// Everything that a game declares, all of it read when this is made.
/// </summary>
public sealed class Decls
{
	readonly GameFiles files;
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

	/// <summary>
	/// The folders decls are in and what those that don't name their type are, in the order the game reads them: Doom3.exe's own
	/// (0x436ad0), then those gamex86.dll adds (0x1003dabd). A file may declare any type by naming it, so each is read for all of
	/// them, and the first definition of a name is the one that's kept (0x435180, "previously defined at").
	/// </summary>
	static readonly (string Folder, string Extension, string Type)[] sources =
	[
		("materials", ".mtr", "material"),
		("skins", ".skin", "skin"),
		("sound", ".sndshd", "sound"),
		("def", ".def", "entitydef"),
		("fx", ".fx", "fx"),
		("particles", ".prt", "particle"),
		("af", ".af", "articulatedfigure"),
		("newpdas", ".pda", "pda"),
	];

	public Decls( GameFiles files )
	{
		this.files = files;

		var declared = new List<(string Path, string Type, string Name, string Body)>();
		foreach ( var (folder, extension, type) in sources )
			foreach ( var path in files.In( folder, extension ) )
				ReadFile( path, type, declared );

		// What reads a table can come before it.
		foreach ( var (path, type, name, body) in declared )
			if ( type == "table" )
				Read( path, name, () => tables.TryAdd( DeclName.Normalize( name ), Table.Parse( DeclName.Normalize( name ), new Lexer( body ) ) ) );
		foreach ( var (path, type, name, body) in declared )
			if ( type != "table" )
				Read( path, name, () => Declare( path, type, name, new Lexer( body ) ) );
	}

	void Declare( string path, string type, string name, Lexer lexer )
	{
		name = type is "material" or "skin" ? DeclName.Normalize( name ) : name.ToLowerInvariant();
		switch ( type )
		{
			case "material" when !Has( materials, name ):
				AddMaterial( MaterialDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) ) );
				materialSources[name] = path;
				break;
			case "skin" when !Has( skins, name ): skins[name] = SkinDecl.Parse( name, lexer ); break;
			case "sound" when !Has( sounds, name ): sounds[name] = SoundShaderDecl.Parse( name, lexer ); soundSources[name] = path; break;
			case "model" when !Has( models, name ): models[name] = ModelDecl.Parse( name, lexer ); modelSources[name] = path; break;
			case "entitydef" when !Has( entities, name ): entities[name] = EntityDecl.Parse( name, lexer ); entitySources[name] = path; break;
			case "mapdef" when !Has( maps, name ): maps[name] = EntityDecl.Parse( name, lexer ); break;
			case "fx" when !Has( fxs, DeclName.Normalize( name ) ): fxs[DeclName.Normalize( name )] = FxDecl.Parse( name, lexer ); break;
			case "particle" when !Has( particles, name ):
				particles[name] = ParticleDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) );
				particleSources[name] = path;
				break;
			case "articulatedfigure" when !Has( figures, name ): figures[name] = ArticulatedFigure.Parse( name, lexer ); break;
			case "pda" when !Has( pdas, name ): pdas[name] = PdaDecls.ParsePda( name, lexer ); break;
			case "email" when !Has( emails, name ): emails[name] = PdaDecls.ParseEmail( name, lexer ); break;
			case "audio" when !Has( audios, name ): audios[name] = PdaDecls.ParseAudio( name, lexer ); break;
			case "video" when !Has( videos, name ): videos[name] = PdaDecls.ParseVideo( name, lexer ); break;
		}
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

	/// <summary>The declarations of a file. Those that don't say what they are have the file's own type.</summary>
	void ReadFile( string path, string defaultType, List<(string Path, string Type, string Name, string Body)> declared ) => Read( path, null, () =>
	{
		foreach ( var (header, body) in SplitDecls( files.ReadText( path ).TrimEnd( '\0' ) ) )
			if ( header.Length > 0 )
				declared.Add( (path, header.Length > 1 ? header[0].ToLowerInvariant() : defaultType, header[^1], body) );
	} );

	/// <remarks>
	/// Whatever one declaration (or one file) throws is put in <see cref="Errors"/> and the rest are read: any exception, not
	/// only the parse errors the readers throw on purpose, since one unexpected one (a number that doesn't parse, a key
	/// missing) would otherwise abort the whole mount.
	/// </remarks>
	void Read( string path, string name, Action read )
	{
		try
		{
			read();
		}
		catch ( Exception ex )
		{
			var where = name is null ? path : $"{path}: {name}";
			errors.Add( ex is InvalidDataException or IndexOutOfRangeException ? $"{where}: {ex.Message}" : $"{where}: {ex.GetType().Name}: {ex.Message}" );
		}
	}

	/// <summary>
	/// Splits text up by its outermost braces, so that those that can't be read only affect themselves. One that's still open
	/// at the end of the text goes up to there, as in the game, and gets the braces it lacks (dhewm3 lists and reads the three
	/// there are: mc1_berneche.pda's audio log, erebus5_gibson.pda's last email and hellportal.fx).
	/// </summary>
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
				yield return (Words( text[headerStart..bodyStart] ), text[bodyStart..(i + 1)]);
				headerStart = i + 1;
			}
		}
		if ( depth > 0 )
			yield return (Words( text[headerStart..bodyStart] ), $"{text[bodyStart..]}\n{new string( '}', depth )}");

		static string[] Words( string text )
		{
			var header = new Lexer( text );
			var words = new List<string>();
			while ( !header.AtEnd ) words.Add( header.Next().Text );
			return words.ToArray();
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
		var chain = ChainOf( model );
		return (chain.Select( x => x.Mesh ).FirstOrDefault( x => x is not null ),
			chain.Select( x => x.Skin ).FirstOrDefault( x => x is not null ),
			chain.Select( x => x.Offset ).FirstOrDefault( x => x != default ),
			AnimationsOf( chain ).Select( x => (x.Name, x.Paths) ).ToArray());
	}

	/// <summary>What happens on frames of a model's animations, those that it gets from others included.</summary>
	public IEnumerable<FrameCommand> CommandsOf( ModelDecl model ) => ChainOf( model ).SelectMany( x => x.FrameCommands.Values ).SelectMany( x => x );

	/// <summary>A model and those that it's based on, from it to the first.</summary>
	List<ModelDecl> ChainOf( ModelDecl model )
	{
		var chain = new List<ModelDecl>();
		for ( var next = model; next is not null && !chain.Contains( next ); next = next.Parent is null ? null : models.GetValueOrDefault( next.Parent ) )
			chain.Add( next );
		return chain;
	}

	/// <summary>
	/// The animations of a model, each with the declaration that it's from. One declared again takes the place of the one
	/// it's based on (gamex86.dll 0x100d1b10), and <c>remove</c> takes away all of a name, with or without a number after it
	/// (0x100d6a7c).
	/// </summary>
	static List<(string Name, IReadOnlyList<string> Paths, ModelDecl From)> AnimationsOf( List<ModelDecl> chain )
	{
		var animations = new List<(string Name, IReadOnlyList<string> Paths, ModelDecl From)>();
		foreach ( var decl in Enumerable.Reverse( chain ) )
		{
			foreach ( var removed in decl.Removed )
				animations.RemoveAll( x => x.Name.Equals( removed, StringComparison.OrdinalIgnoreCase ) || ModelDecl.BaseName( x.Name ).Equals( removed, StringComparison.OrdinalIgnoreCase ) );
			foreach ( var (name, paths) in decl.Animations )
			{
				int index = animations.FindIndex( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) );
				if ( index < 0 )
					animations.Add( (name, paths, decl) );
				else
					animations[index] = (name, paths, decl);
			}
		}
		return animations;
	}

	/// <summary>
	/// What a model is animated with: its animations with what each one's block says, which goes with the declaration that
	/// has the animation (declaring one again clears it, gamex86.dll 0x100cbaa0), and the joints of its channels. Joints
	/// belong to a mesh, so channels of what it's based on are only kept up to where it gets a mesh of its own.
	/// </summary>
	public (IReadOnlyList<ActorAnimation> Animations, IReadOnlyList<(string Channel, string Joints)> Channels) ResolveActor( ModelDecl model )
	{
		var chain = ChainOf( model );
		var animations = AnimationsOf( chain ).Select( x =>
		{
			var flags = x.From.Flags.GetValueOrDefault( x.Name );
			bool turns = flags.HasFlag( AnimationFlags.Turns ), hasMore = x.Paths.Count > 1;
			return new ActorAnimation( x.Name, ModelDecl.BaseName( x.Name ), x.Paths[0], flags,
				x.From.FrameCommands.TryGetValue( x.Name, out var commands ) ? commands.OrderBy( y => y.Frame ).ToArray() : [],
				turns && hasMore ? x.Paths[1] : null, !turns && hasMore ? [.. x.Paths.Skip( 1 )] : null );
		} ).ToArray();
		var channels = new List<(string Channel, string Joints)>();
		foreach ( var decl in Enumerable.Reverse( chain ) )
		{
			if ( decl.Mesh is not null )
				channels.Clear();
			foreach ( var channel in decl.Channels )
			{
				// One declared again has its joints replaced.
				channels.RemoveAll( x => x.Channel.Equals( channel.Channel, StringComparison.OrdinalIgnoreCase ) );
				channels.Add( channel );
			}
		}
		return (animations, channels);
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
