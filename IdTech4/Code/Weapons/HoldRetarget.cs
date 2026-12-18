namespace IdTech4.Weapons;

/// <summary>
/// Puts the Doom 3 marine's weapon animations (the player model's torso clips) on another skeleton, bone to bone: each
/// mapped bone takes its marine partner's rotation in model space, times one fixed correction per bone for the different
/// rest poses (matched on two axes: the bone's direction and a second one, so elbows stay on their hinge). Positions are
/// the target's own. Unmapped bones keep their rest pose on their parent. Two bones are added per frame: the hold bone,
/// where the weapon's world model goes (the marine's attach joint, as the game binds the world model there), and the
/// off hand's IK target, where the marine's other hand is relative to the gun (see <see cref="Frame"/>).
/// </summary>
/// <remarks>
/// The table and the correction are the package 2e feasibility study's (PLAN.md "Package 2e"). The marine's rest pose is
/// <c>spplayer.md5mesh</c>; <c>mpplayer.md5mesh</c> is the same skeleton turned 90° about Z.
/// </remarks>
public sealed class HoldRetarget
{
	/// <summary>A bone of the skeleton the clips are made for: its name, parent and rest pose in model space.</summary>
	public readonly record struct TargetBone( string Name, int Parent, Transform Rest );

	/// <summary>Which marine joint each bone takes its rotation from, and which child each one's direction is measured to.</summary>
	readonly record struct Pair( string Target, string Source, string TargetChild, string SourceChild );

	static readonly Pair[] Table = BuildTable();

	static Pair[] BuildTable()
	{
		var pairs = new List<Pair>
		{
			new( "pelvis", "Hips", "spine_0", "Waist" ),
			new( "spine_0", "Waist", "spine_1", "Chest" ),
			// Chest pivots at 0.40 of the hips-to-neck height, spine_1 at 0.37; spine_2 rides on spine_1 (the marine's
			// Shoulders is rigid on Chest).
			new( "spine_1", "Chest", "neck_0", "loneckcontrol" ),
			// Not the neck and head: the marine's head is an entity of its own bound to Shoulders (rigid on Chest), so its
			// neckcontrol and headcontrol joints move nothing that's seen. They ride on spine_2 here.
		};
		foreach ( var s in new[] { "L", "R" } )
		{
			pairs.Add( new( $"clavicle_{s}", $"{s}shldr", $"arm_upper_{s}", $"{s}uparm" ) );
			pairs.Add( new( $"arm_upper_{s}", $"{s}uparm", $"arm_lower_{s}", $"{s}loarm" ) );
			pairs.Add( new( $"arm_lower_{s}", $"{s}loarm", $"hand_{s}", $"{s}hand1" ) );
			// The skinned, animated hand is hand1 (hand moves in one clip only).
			pairs.Add( new( $"hand_{s}", $"{s}hand1", $"finger_middle_0_{s}", $"{s}fings1" ) );
			string thumb1 = s == "L" ? "lthumb1" : "Rthumb1";
			pairs.Add( new( $"finger_thumb_0_{s}", thumb1, $"finger_thumb_1_{s}", $"{s}thumb2" ) );
			pairs.Add( new( $"finger_thumb_1_{s}", $"{s}thumb2", $"finger_thumb_2_{s}", $"{s}thumb3" ) );
			pairs.Add( new( $"finger_thumb_2_{s}", $"{s}thumb3", null, null ) );
			pairs.Add( new( $"finger_index_0_{s}", $"{s}index1", $"finger_index_1_{s}", $"{s}index2" ) );
			pairs.Add( new( $"finger_index_1_{s}", $"{s}index2", $"finger_index_2_{s}", $"{s}index3" ) );
			pairs.Add( new( $"finger_index_2_{s}", $"{s}index3", null, null ) );
			// The marine has one chain for the middle, ring and little fingers.
			foreach ( var finger in new[] { "middle", "ring", "pinky" } )
			{
				pairs.Add( new( $"finger_{finger}_0_{s}", $"{s}fings1", $"finger_{finger}_1_{s}", $"{s}fings2" ) );
				pairs.Add( new( $"finger_{finger}_1_{s}", $"{s}fings2", $"finger_{finger}_2_{s}", $"{s}fings3" ) );
				pairs.Add( new( $"finger_{finger}_2_{s}", $"{s}fings3", null, null ) );
			}
		}
		return pairs.ToArray();
	}

	readonly TargetBone[] bones;
	readonly Transform[] restLocal;
	readonly Dictionary<string, int> targetIndex = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Per target bone: the marine joint's name it follows (null if none) and its correction.</summary>
	readonly string[] partner;
	readonly Rotation[] correction;

	/// <summary>The marine's rest pose in model space, by joint name.</summary>
	readonly Dictionary<string, Transform> sourceRest = new( StringComparer.OrdinalIgnoreCase );

	public IReadOnlyList<TargetBone> Bones => bones;

	/// <summary>The index of a bone of the target skeleton by name, or -1.</summary>
	public int IndexOf( string name ) => name is not null && targetIndex.TryGetValue( name, out var i ) ? i : -1;

	/// <param name="sourceRest">The marine's joints in its rest pose, model space (<c>spplayer.md5mesh</c>).</param>
	/// <param name="target">The target skeleton's bones, parents before children, rest poses in model space.</param>
	public HoldRetarget( IEnumerable<(string Name, Transform Pose)> sourceRest, IReadOnlyList<TargetBone> target )
	{
		foreach ( var (name, pose) in sourceRest )
			this.sourceRest.TryAdd( name, pose );
		bones = target.ToArray();
		for ( int i = 0; i < bones.Length; i++ )
			targetIndex.TryAdd( bones[i].Name, i );
		restLocal = new Transform[bones.Length];
		for ( int i = 0; i < bones.Length; i++ )
			restLocal[i] = bones[i].Parent < 0 ? bones[i].Rest : bones[bones[i].Parent].Rest.ToLocal( bones[i].Rest );

		partner = new string[bones.Length];
		correction = new Rotation[bones.Length];
		var turns = new Dictionary<string, Rotation>( StringComparer.OrdinalIgnoreCase );
		// Bones without a child to measure to (finger tips, the head) take their parent's turn: done after the rest.
		foreach ( var pair in Table.OrderBy( x => x.TargetChild is null ? 1 : 0 ) )
		{
			int t = IndexOf( pair.Target );
			if ( t < 0 || !this.sourceRest.TryGetValue( pair.Source, out var s ) )
				continue;
			Rotation turn;
			if ( pair.TargetChild is not null && IndexOf( pair.TargetChild ) is >= 0 and var tc && this.sourceRest.TryGetValue( pair.SourceChild, out var sc ) )
			{
				var targetDirection = bones[tc].Rest.Position - bones[t].Rest.Position;
				var sourceDirection = sc.Position - s.Position;
				turn = FrameTurn( targetDirection, Secondary( pair.Target, true ), sourceDirection, Secondary( pair.Target, false ) );
			}
			else
			{
				turn = bones[t].Parent >= 0 && turns.TryGetValue( bones[bones[t].Parent].Name, out var parentTurn ) ? parentTurn : Rotation.Identity;
			}
			turns[pair.Target] = turn;
			partner[t] = pair.Source;
			// target = source × O, with O = source rest⁻¹ × A × target rest (A turns the target's rest frame onto the source's)
			correction[t] = s.Rotation.Inverse * turn * bones[t].Rest.Rotation;
		}
	}

	/// <summary>
	/// The second axis of a bone's frame (the first being its direction): body forward for clavicles and legs, the elbow's
	/// hinge for arms, across the palm for hands and fingers, body left for the spine, neck and head.
	/// </summary>
	Vector3 Secondary( string bone, bool target )
	{
		if ( bone.StartsWith( "leg_" ) || bone.StartsWith( "clavicle" ) )
			return Vector3.Forward;
		bool arm = bone.StartsWith( "arm_" );
		bool hand = bone.StartsWith( "hand" ) || bone.StartsWith( "finger" );
		if ( !arm && !hand )
			return Vector3.Left;
		string side = bone[^1..];
		if ( arm )
		{
			var (upper, lower, wrist) = target
				? (TargetRest( $"arm_upper_{side}" ), TargetRest( $"arm_lower_{side}" ), TargetRest( $"hand_{side}" ))
				: (SourceRest( $"{side}uparm" ), SourceRest( $"{side}loarm" ), SourceRest( $"{side}hand1" ));
			return Vector3.Cross( lower - upper, wrist - lower );
		}
		return target
			? TargetRest( $"finger_index_0_{side}" ) - TargetRest( $"finger_pinky_0_{side}" )
			: SourceRest( $"{side}index1" ) - SourceRest( $"{side}fings1" );
	}

	Vector3 TargetRest( string name ) => IndexOf( name ) is >= 0 and var i ? bones[i].Rest.Position : Vector3.Zero;
	Vector3 SourceRest( string name ) => sourceRest.TryGetValue( name, out var t ) ? t.Position : Vector3.Zero;

	/// <summary>The turn that takes the frame (d, n) of the target onto the frame (d, n) of the source.</summary>
	static Rotation FrameTurn( Vector3 targetDirection, Vector3 targetSecond, Vector3 sourceDirection, Vector3 sourceSecond )
	{
		return Frame( sourceDirection, sourceSecond ) * Frame( targetDirection, targetSecond ).Inverse;

		// The rotation whose X axis is d and whose Y axis is n made square to it.
		static Rotation Frame( Vector3 d, Vector3 n )
		{
			d = d.Normal;
			n = (n - d * Vector3.Dot( n, d )).Normal;
			return Rotation.LookAt( d, Vector3.Cross( d, n ) );
		}
	}

	/// <summary>Which hand holds the weapon, and which bones carry the gun and the other hand's grip.</summary>
	public sealed record Hands( string WeaponHand, string OffHand, string HoldBone, string GripBone, string SourceWeaponHand, string SourceOffHand );

	/// <summary>Right-handed weapons: the gun on <c>hold_R</c>, the left hand's grip on <c>hand_L_to_R_ikrule</c>.</summary>
	public static readonly Hands RightHanded = new( "hand_R", "hand_L", "hold_R", "hand_L_to_R_ikrule", "Rhand1", "Lhand1" );

	/// <summary>The rocket launcher (its attach joint is on the left hand): mirrored.</summary>
	public static readonly Hands LeftHanded = new( "hand_L", "hand_R", "hold_L", "hand_R_to_L_ikrule", "Lhand1", "Rhand1" );

	/// <summary>
	/// How far apart the marine's wrists are when the other hand is taken to be on the gun: fully under the first, not at
	/// all over the second, in between linearly. Chosen from the clips (two-handed holds 8 to 20 in apart, one-handed ones
	/// 34 to 48), not from the game.
	/// </summary>
	public const float GripNear = 24, GripFar = 30;

	/// <summary>
	/// One frame of a marine animation on the target skeleton, as parent-local transforms in the target's bone order.
	/// </summary>
	/// <param name="source">The marine's joints in model space, by name.</param>
	/// <param name="attach">The weapon's attach joint (its <c>joint_attach</c>), or null for none (fists).</param>
	/// <param name="hands">Which hand holds it.</param>
	/// <remarks>
	/// The hold bone is put where the attach joint is: its rotation in model space as the marine's (the gun is turned as in
	/// the game), its place the target's weapon hand plus the attach joint's offset from the marine's hand (the gun stays
	/// full size in a smaller hand). The grip bone is where the marine's other hand is relative to the attach joint, turned
	/// as that hand would be by the table; when the hands are far apart (<see cref="GripNear"/>) it's the other hand's own
	/// retargeted place, so the IK on it changes nothing.
	/// </remarks>
	public Transform[] Frame( Func<string, Transform?> source, string attach, Hands hands )
	{
		var world = new Transform[bones.Length];
		Place( null );

		// The spine's lean: each segment follows its partner's direction, but the marine's waist-to-chest and chest-to-neck
		// segments are split differently from spine_0 and spine_1 + spine_2 (8.7 / 14.1 in against 4.4 / 13), so where the
		// chest bends over the waist, following segment by segment leans the body further than the marine (chaingun_fire:
		// 16° against 11°). spine_1 is turned by the rest of the way, so the line from spine_0 to the neck lies along the
		// marine's Waist to loneckcontrol.
		int s0 = IndexOf( "spine_0" ), s1 = IndexOf( "spine_1" ), neck = IndexOf( "neck_0" );
		if ( s0 >= 0 && s1 >= 0 && neck >= 0 && source( "Waist" ) is { } waist && source( "loneckcontrol" ) is { } sourceNeck )
		{
			var want = (sourceNeck.Position - waist.Position).Normal;
			var have = world[neck].Position - world[s0].Position;
			var target = world[s0].Position + want * have.Length;
			var from = world[neck].Position - world[s1].Position;
			var to = target - world[s1].Position;
			if ( from.Length > 0.01f && to.Length > 0.01f )
				Place( (s1, Rotation.FromToRotation( from.Normal, to.Normal ) * world[s1].Rotation) );
		}

		void Place( (int Bone, Rotation Rotation)? turned )
		{
			for ( int i = 0; i < bones.Length; i++ )
			{
				int parent = bones[i].Parent;
				var placed = parent < 0 ? restLocal[i] : world[parent].ToWorld( restLocal[i] );
				if ( turned is { } t && t.Bone == i )
					placed = placed.WithRotation( t.Rotation );
				else if ( partner[i] is { } joint && source( joint ) is { } s )
					placed = placed.WithRotation( s.Rotation * correction[i] );
				world[i] = placed;
			}
		}

		int hand = IndexOf( hands.WeaponHand ), off = IndexOf( hands.OffHand );
		int hold = IndexOf( hands.HoldBone ), grip = IndexOf( hands.GripBone );
		if ( attach is not null && source( attach ) is { } attacher && source( hands.SourceWeaponHand ) is { } sourceHand
			&& source( hands.SourceOffHand ) is { } sourceOff && hand >= 0 && hold >= 0 )
		{
			var gun = new Transform( world[hand].Position + (attacher.Position - sourceHand.Position), attacher.Rotation );
			world[hold] = gun;
			if ( off >= 0 && grip >= 0 )
			{
				var held = new Transform( gun.Position + (sourceOff.Position - attacher.Position), world[off].Rotation );
				float distance = sourceOff.Position.Distance( sourceHand.Position );
				float weight = Math.Clamp( (GripFar - distance) / (GripFar - GripNear), 0, 1 );
				world[grip] = new Transform( Vector3.Lerp( world[off].Position, held.Position, weight ), world[off].Rotation );
			}
		}
		else if ( grip >= 0 && off >= 0 )
		{
			world[grip] = world[off];
		}

		// Bones under the hold and grip bones (none on the engine's human) would follow them.
		var local = new Transform[bones.Length];
		for ( int i = 0; i < bones.Length; i++ )
			local[i] = bones[i].Parent < 0 ? world[i] : world[bones[i].Parent].ToLocal( world[i] );
		return local;
	}

	/// <summary>A marine animation frame's joints in model space, by name.</summary>
	public static Dictionary<string, Transform> SourcePose( Formats.Md5Anim animation, int frame )
	{
		var local = animation.ReadFrame( frame );
		var model = Formats.Md5Anim.ToModel( local, x => animation.Joints[x].Parent );
		var pose = new Dictionary<string, Transform>( model.Length, StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < model.Length; i++ )
			pose.TryAdd( animation.Joints[i].Name, model[i] );
		return pose;
	}
}
