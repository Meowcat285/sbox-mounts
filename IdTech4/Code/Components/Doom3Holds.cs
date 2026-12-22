using IdTech4.Formats;
using IdTech4.Weapons;
using Sandbox.Animation;

namespace IdTech4;

/// <summary>
/// Third-person holds from Doom 3's own animations: the marine's torso clips for a weapon (<c>model_sp_marine</c>'s
/// <c>&lt;weapon&gt;_idle</c>, <c>_aim</c>, <c>_fire1</c>, ...) put on the engine's human skeleton (<see cref="HoldRetarget"/>),
/// played by a graph made at run time in the player graph's <c>hold_pose</c> slot (Sandbox's <c>sandbox_player.ag</c>:
/// an upper-body layer blended in model space over <c>human.ag</c>).
/// </summary>
/// <remarks>
/// <para>
/// A graph in that slot can't be given parameters of its own: it follows the player graph's parameters of the same name
/// and type. So what it plays comes in three of the player graph's float parameters that only drive its own upper body
/// (which the slot's layer replaces): <see cref="ParamCurrent"/> and <see cref="ParamPrevious"/> each hold an
/// animation's index plus how far into it it is (0 to 1), and <see cref="ParamBlend"/> how much of the previous one is
/// still blended in. Pitch comes from <c>aim_body_pitch</c>, which the player controller sets every frame.
/// </para>
/// <para>
/// The game blends each animation's down, centre and up clips by the view's pitch (gamex86.dll 0x1007416E..0x10074235:
/// down = pitch / 90 looking down, up = −pitch / 90 looking up, centre the rest), so the clips carry the aim's pitch
/// themselves: the player graph's own LookAt pitch is turned off while a hold plays (<c>hold_pose_pitch_weight</c> 0).
/// Yaw: <c>aim_body_yaw</c> (see the LookAt in <see cref="Build"/>).
/// </para>
/// </remarks>
public static class Doom3Holds
{
	/// <summary>The player graph's slot.</summary>
	public const string Slot = "hold_pose";

	/// <summary>The skeleton of the engine's human bodies (male and female share it).</summary>
	public const string SkeletonPath = "models/citizen_human/animgraphs/human.skel";

	/// <summary>The player graph's float parameters the hold graph follows: the animation playing, the one before, how much of it.</summary>
	public const string ParamCurrent = "holdtype_pose", ParamPrevious = "holdtype_pose_hand", ParamBlend = "holdtype_attack";

	/// <summary>The fraction of an animation is kept under 1 so that it never rounds up into the next index.</summary>
	const float MaxFraction = 0.9995f;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeBuild = new( "Doom3Holds.Build" );

	/// <summary>What one weapon's holds are made of.</summary>
	public sealed class HoldSet
	{
		public Graph Graph { get; init; }

		/// <summary>The animations, by the name the player script plays (without the weapon's prefix), in graph order.</summary>
		public IReadOnlyList<string> Names { get; init; }

		/// <summary>How long each plays in seconds (the centre clip's).</summary>
		public IReadOnlyList<float> Durations { get; init; }

		/// <summary>The bone the world model goes on.</summary>
		public string HoldBone { get; init; }

		public int IndexOf( string name )
		{
			for ( int i = 0; i < Names.Count; i++ )
			{
				if ( Names[i].Equals( name, StringComparison.OrdinalIgnoreCase ) )
					return i;
			}
			return -1;
		}

		/// <summary>The packed value of an animation <paramref name="seconds"/> in (wrapping if it cycles).</summary>
		public float Pack( int index, float seconds, bool cycle )
		{
			if ( index < 0 || index >= Names.Count )
				return 0;
			float length = Durations[index];
			float fraction = length <= 0 ? 0 : cycle ? (seconds / length) % 1 : seconds / length;
			return index + Math.Clamp( fraction, 0, MaxFraction );
		}
	}

	static readonly Dictionary<(IdTech4Mount, string), HoldSet> sets = [];
	static readonly Dictionary<IdTech4Mount, HoldRetarget> retargets = [];
	static Skeleton skeleton;

	/// <summary>A mount's holds go, as it's shut down.</summary>
	internal static void Forget( IdTech4Mount mount )
	{
		foreach ( var key in sets.Keys.Where( x => x.Item1 == mount ).ToArray() )
			sets.Remove( key );
		retargets.Remove( mount );
	}

	/// <summary>The marine model whose animations are used: <c>player_doommarine</c>'s.</summary>
	static ModelDecl MarineModel( IdTech4Mount game ) =>
		game.Decls.Entities.GetValueOrDefault( "player_doommarine" ) is { } player && game.Decls.ValueOf( player, "model" ) is { } name
			? game.Decls.Models.GetValueOrDefault( name ) : null;

	/// <summary>The weapon's prefix on the marine's animations: its entityDef's name without <c>weapon_</c>.</summary>
	public static string Prefix( string weaponDef ) => weaponDef.StartsWith( "weapon_", StringComparison.OrdinalIgnoreCase ) ? weaponDef["weapon_".Length..] : weaponDef;

	/// <summary>A weapon's holds, made the first time (null if the game isn't mounted here, it has no marine model or the weapon no animations).</summary>
	public static HoldSet For( IdTech4Mount game, string weaponDef )
	{
		if ( game?.Decls is null || string.IsNullOrEmpty( weaponDef ) )
			return null;
		// Made again if its graph has gone (the engine freed it).
		if ( sets.TryGetValue( (game, weaponDef), out var known ) && (known is null || known.Graph is { IsValid: true, IsError: false }) )
			return known;
		HoldSet set = null;
		try
		{
			using ( ScopeBuild.Start() )
				set = Build( game, weaponDef );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException )
		{
			Log.Warning( $"Doom 3: no third-person holds for {weaponDef}: {ex.Message}" );
		}
		sets[(game, weaponDef)] = set;
		return set;
	}

	static HoldRetarget RetargetFor( IdTech4Mount game )
	{
		if ( retargets.TryGetValue( game, out var known ) )
			return known;
		HoldRetarget made = null;
		skeleton ??= Skeleton.Load( SkeletonPath );
		if ( skeleton.IsValid() && MarineModel( game ) is { } decl && game.Decls.Resolve( decl ).Mesh is { } mesh && game.Files.Has( mesh ) )
		{
			var marine = new Md5Mesh( game.Files.ReadText( mesh ) );
			var bones = skeleton.Bones;
			var model = new Transform[bones.Count];
			var targets = new HoldRetarget.TargetBone[bones.Count];
			for ( int i = 0; i < bones.Count; i++ )
			{
				var bone = bones[i];
				model[i] = bone.ParentIndex < 0 ? bone.LocalTransform : model[bone.ParentIndex].ToWorld( bone.LocalTransform );
				targets[i] = new HoldRetarget.TargetBone( bone.Name, bone.ParentIndex, model[i] );
			}
			made = new HoldRetarget( marine.Joints.Select( x => (x.Name, x.Pose) ), targets );
		}
		retargets[game] = made;
		return made;
	}

	static HoldSet Build( IdTech4Mount game, string weaponDef )
	{
		if ( RetargetFor( game ) is not { } retarget || MarineModel( game ) is not { } decl )
			return null;
		string prefix = Prefix( weaponDef ) + "_";
		var animations = game.Decls.Resolve( decl ).Animations
			.Where( x => x.Name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) && x.Paths.Count > 0 )
			.ToArray();
		if ( animations.Length == 0 )
			return null;

		string attach = game.Decls.Entities.GetValueOrDefault( weaponDef ) is { } entity ? game.Decls.ValueOf( entity, "joint_attach" ) : null;
		var hands = attach is not null && IsOnLeftHand( game, attach ) ? HoldRetarget.LeftHanded : HoldRetarget.RightHanded;

		var clips = new Dictionary<string, (Clip Clip, float Seconds)>( StringComparer.OrdinalIgnoreCase );
		(Clip Clip, float Seconds) ClipOf( string path )
		{
			if ( clips.TryGetValue( path, out var made ) )
				return made;
			var animation = new Md5Anim( game.Files.ReadText( path ) );
			var builder = new ClipBuilder { Skeleton = skeleton, FrameRate = animation.FrameRate };
			for ( int f = 0; f < animation.FrameCount; f++ )
			{
				var pose = HoldRetarget.SourcePose( animation, f );
				builder.AddFrame( retarget.Frame( x => pose.TryGetValue( x, out var t ) ? t : null, attach, hands ) );
			}
			made = (builder.Create( $"doom3_hold_{System.IO.Path.GetFileNameWithoutExtension( path )}" ), animation.FrameCount > 1 ? (animation.FrameCount - 1) / animation.FrameRate : 0);
			clips[path] = made;
			return made;
		}

		var names = new List<string>();
		var durations = new List<float>();
		var entries = new List<(Clip Down, Clip Centre, Clip Up)>();
		foreach ( var (name, paths) in animations )
		{
			if ( !paths.All( game.Files.Has ) )
				continue;
			// Three files are the down, centre and up clips that the game blends by pitch (synced anims); one is all of them.
			var centre = ClipOf( paths.Count >= 3 ? paths[1] : paths[0] );
			var down = paths.Count >= 3 ? ClipOf( paths[0] ).Clip : centre.Clip;
			var up = paths.Count >= 3 ? ClipOf( paths[2] ).Clip : centre.Clip;
			names.Add( name[prefix.Length..] );
			durations.Add( centre.Seconds );
			entries.Add( (down, centre.Clip, up) );
		}
		if ( entries.Count == 0 )
			return null;

		var b = Graph.Builder.WithSkeleton( skeleton );
		var current = b.FloatParameter( ParamCurrent );
		var previous = b.FloatParameter( ParamPrevious );
		var blend = b.FloatParameter( ParamBlend );
		var pitch = b.FloatParameter( "aim_body_pitch" );
		var yaw = b.FloatParameter( "aim_body_yaw" );

		GraphBuilder.Node Playing( GraphBuilder.Node packed )
		{
			var index = b.Floor( packed );
			var time = b.Fraction( packed );
			var options = new List<GraphBuilder.Node>();
			foreach ( var (down, centre, up) in entries )
			{
				if ( ReferenceEquals( down, centre ) && ReferenceEquals( up, centre ) )
				{
					options.Add( b.TimeControlledClip( centre, time ) );
					continue;
				}
				options.Add( b.BlendSpace( pitch, false )
					.Add( -90, b.TimeControlledClip( up, time ) )
					.Add( 0, b.TimeControlledClip( centre, time ) )
					.Add( 90, b.TimeControlledClip( down, time ) ) );
			}
			if ( options.Count == 1 )
				return options[0];
			var space = b.BlendSpace( index, false );
			for ( int i = 0; i < options.Count; i++ )
				space.Add( i, options[i] );
			return space;
		}

		var pose = b.Blend( Playing( current ), Playing( previous ), blend );
		// The engine's body turns after the view only past a limit (PlayerController.RotationAngleLimit), and the slot's
		// layer takes the upper body in the body's space: the spine is turned by the rest of the way (the player graph's
		// aim_body_yaw), added to the clip's own pose, so the gun points where the view does.
		pose = b.LookAt( pose, b.Constant( 0f ), yaw, new GraphBuilder.LookAtSettings
		{
			ReferenceBone = "root_IK",
			Bones = [new( "spine_2", 1 ), new( "spine_1", 1 ), new( "spine_0", 1 )],
			YawLimit = 180,
			PitchLimit = 90,
		} );
		// The other hand onto the grip that the clips carry in the IK bone (as human.ag's own "Grip IK").
		pose = b.TwoBoneIK( pose, hands.OffHand, b.BoneTarget( hands.GripBone ), new GraphBuilder.TwoBoneIKSettings { BlendTime = 0, WorldSpace = false } );
		var graph = b.Create( pose, $"doom3_hold_{Prefix( weaponDef )}" );
		return new HoldSet { Graph = graph, Names = names, Durations = durations, HoldBone = hands.HoldBone };
	}

	/// <summary>Whether the marine's attach joint is on its left hand (the rocket launcher's).</summary>
	static bool IsOnLeftHand( IdTech4Mount game, string attach )
	{
		if ( MarineModel( game ) is not { } decl || game.Decls.Resolve( decl ).Mesh is not { } mesh || !game.Files.Has( mesh ) )
			return false;
		var joints = new Md5Mesh( game.Files.ReadText( mesh ) ).Joints;
		for ( int i = joints.FirstOrDefault( x => x.Name.Equals( attach, StringComparison.OrdinalIgnoreCase ) ) is { } joint ? joint.Parent : -1; i >= 0; i = joints[i].Parent )
		{
			if ( joints[i].Name.StartsWith( "Lhand", StringComparison.OrdinalIgnoreCase ) )
				return true;
			if ( joints[i].Name.StartsWith( "Rhand", StringComparison.OrdinalIgnoreCase ) )
				return false;
		}
		return false;
	}

	/// <summary>Which hold graph this mount put in each body's slot (connections are lost when the body's controller is remade).</summary>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SkinnedModelRenderer, Graph> connected = new();

	/// <summary>
	/// Put a weapon's holds in a body's slot, if it has the slot. Another weapon's holds there are swapped out; something
	/// else's (Sandbox's camera) is left alone. Gives whether the holds are in it.
	/// </summary>
	public static bool Connect( SkinnedModelRenderer body, HoldSet set )
	{
		if ( !body.IsValid() || set?.Graph is null || !body.Animation.IsValid )
			return false;
		var slots = body.Animation.ExternalGraphs;
		if ( !slots.Contains( Slot ) )
			return false;
		bool ours = connected.TryGetValue( body, out var graph );
		if ( slots.IsConnected( Slot ) )
		{
			if ( ours && graph == set.Graph )
				return true;
			if ( !ours )
				return false;
			slots.Disconnect( Slot );
		}
		slots.Connect( Slot, set.Graph );
		connected.AddOrUpdate( body, set.Graph );
		return true;
	}

	/// <summary>Take a weapon's holds out of a body's slot, if they're what's in it, and give the player graph back its LookAt pitch.</summary>
	public static void Disconnect( SkinnedModelRenderer body, HoldSet set )
	{
		if ( !body.IsValid() || set is null || !connected.TryGetValue( body, out var graph ) || graph != set.Graph )
			return;
		connected.Remove( body );
		if ( !body.Animation.IsValid )
			return;
		var slots = body.Animation.ExternalGraphs;
		if ( slots.Contains( Slot ) && slots.IsConnected( Slot ) )
			slots.Disconnect( Slot );
		// The player graph's own values back (its authored defaults): human.ag reads these three for the engine's holds.
		var parameters = body.Animation.Parameters;
		parameters.TrySet( "hold_pose_pitch_weight", 1f );
		parameters.TrySet( ParamCurrent, 0f );
		parameters.TrySet( ParamPrevious, 0f );
		parameters.TrySet( ParamBlend, 0f );
	}

	/// <summary>
	/// The marine's animation a torso animation name stands for, as idActor's GetAnim finds it (base gamex86.dll
	/// 0x100108d6..0x1001090e): the weapon's prefix (its entityDef's name without <c>weapon_</c>, 0x1007a065..0x1007a078)
	/// and the name first, then the name alone.
	/// </summary>
	/// <remarks>
	/// Each lookup is the model's (idAnimator, 0x100CC520), as the weapons' (Doom3Weapon.FindAnim): a name ending in a digit
	/// is that animation alone, any other one of it and it followed by digits at random (the torso plays "fire", the marine
	/// has <c>machinegun_fire1</c>, <c>flashlight_fire1</c> and <c>_fire2</c>).
	/// </remarks>
	public static (string Name, IReadOnlyList<string> Paths)? FindMarineAnim( IdTech4Mount game, string weaponDef, string name )
	{
		if ( game is null || string.IsNullOrEmpty( name ) || MarineModel( game ) is not { } decl )
			return null;
		var animations = game.Decls.Resolve( decl ).Animations;
		foreach ( var wanted in new[] { string.IsNullOrEmpty( weaponDef ) ? null : $"{Prefix( weaponDef )}_{name}", name } )
		{
			if ( wanted is null )
				continue;
			bool exact = char.IsAsciiDigit( wanted[^1] );
			var found = animations.Where( x => x.Paths.Count > 0 && (exact
				? x.Name.Equals( wanted, StringComparison.OrdinalIgnoreCase )
				: x.Name.TrimEnd( "0123456789".ToCharArray() ).Equals( wanted, StringComparison.OrdinalIgnoreCase )) ).ToArray();
			if ( found.Length > 0 )
				return found[System.Random.Shared.Next( found.Length )];
		}
		return null;
	}

	/// <summary>
	/// What the hold plays: <paramref name="current"/> so far in, blended over <paramref name="previous"/> by
	/// <paramref name="previousWeight"/> (1 is all the previous one).
	/// </summary>
	public static void Pose( SkinnedModelRenderer body, float current, float previous, float previousWeight )
	{
		var parameters = body.Animation.Parameters;
		parameters.TrySet( ParamCurrent, current );
		parameters.TrySet( ParamPrevious, previous );
		parameters.TrySet( ParamBlend, Math.Clamp( previousWeight, 0, 1 ) );
		parameters.TrySet( "hold_pose_pitch_weight", 0f );
	}
}
