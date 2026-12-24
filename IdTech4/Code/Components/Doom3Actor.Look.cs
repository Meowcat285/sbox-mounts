using IdTech4.Scripting;

namespace IdTech4;

// Where an actor's head and shoulders are turned (UpdateAnimationControllers, 0x100b4340 in base gamex86.dll). The host says
// whom it looks at; every machine turns its joints to them by itself, in the game's frames. Its eyes don't turn in its head:
// their materials would have to be drawn differently for that.
public sealed partial class Doom3Actor
{
	/// <summary>
	/// A joint that turns when it looks somewhere, by how much of the way in pitch, yaw and roll, and which of them it's on (-1
	/// for none). One that has no share only stays where its animation has it (see <see cref="SetUpLook"/>).
	/// </summary>
	sealed record LookJoint( string Name, Vector3 Share, int Parent );

	List<LookJoint> lookJoints;
	Transform[] lookDeltas;
	Angles lookMin, lookMax;

	/// <summary>How far its eyes turn before its head follows at once, and else how long that takes (milliseconds).</summary>
	Angles eyesMin, eyesMax;
	float eyeRate, headRate, alignTime, eyesBelow;

	/// <summary>The joint that its eyes are at, wherever its animations have that (<c>bone_focus</c>), or null.</summary>
	string focusJoint;

	/// <summary>Whom it looks at until when, on the host (+0x1258, +0x1268), and whether its joints and eyes may turn (+0x1254, +0xF51).</summary>
	ScriptEntity lookedAt;
	int looksUntil;
	bool turnsJoints = true, movesEyes = true;

	/// <summary>Whom it looks at, if anyone.</summary>
	[Sync( SyncFlags.FromHost )] GameObject Focus { get; set; }

	/// <summary>Where the eyes of an enemy that it has lost sight of were last.</summary>
	[Sync( SyncFlags.FromHost )] Vector3? FocusPlace { get; set; }

	// On every machine
	Vector3 focusAt;
	Angles lookAngles, lookGoal, eyeAngles;
	int lookedLast = -1, alignsAt, alignsUntil;
	GameObject focusedLast;
	bool looksAway;

	/// <summary>What scripts ask of where it looks.</summary>
	bool TryCallLook( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// 0x100c20d0, 0x100c21c0
			case "lookAt":
				LookAt( c.Entity( 0 ), c.Float( 1 ) );
				return true;
			case "lookAtEnemy":
				LookAt( enemy, c.Float( 0 ) );
				return true;
			// 0x100bf910
			case "setBoneMod":
				turnsJoints = c.Bool( 0 );
				return true;
			case "enableEyeFocus":
				movesEyes = true;
				return true;
			case "disableEyeFocus":
				movesEyes = false;
				return true;
		}
		return false;
	}

	void LookAt( ScriptEntity whom, float seconds ) => (lookedAt, looksUntil) = (whom, script.Now + (int)(seconds * 1000));

	/// <summary>On the host at the end of its frame: whom it looks at, for everybody.</summary>
	void PublishLook()
	{
		var focus = !IsDead && turnsJoints && movesEyes && script.Now < looksUntil ? Doom3EntityEvents.ObjectOf( lookedAt ) : null;
		if ( !focus.IsValid() )
			focus = null;
		if ( Focus != focus )
			Focus = focus;
		Vector3? place = focus is not null && lookedAt == enemy && !SeesEnemy ? enemyAt + enemyEyes : null;
		if ( FocusPlace != place )
			FocusPlace = place;
	}

	void SetUpLook()
	{
		lookJoints = [];
		const string prefix = "look_joint ";
		var shares = new Dictionary<string, Vector3>( StringComparer.OrdinalIgnoreCase );
		foreach ( var key in Doom3EntityEvents.KeysOf( Entity ).Where( x => x.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) )
			if ( Doom3EntityEvents.Vector( Key( key ) ) is var share && share != Vector3.Zero )
				shares[key[prefix.Length..].Trim()] = share;
		var joints = bodyModel.Mesh.Joints;
		// Once one with a ragdoll's part is put somewhere, the engine draws all joints between the ragdoll's parts as the mesh has
		// them, not as they're animated, and what's on them with them: a guard's hips and legs. So those are put where their
		// animation has them.
		var parts = (Renderer.Model.Physics?.Parts.Select( x => x.BoneName ) ?? []).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var placed = new bool[joints.Count];
		var holdsParts = new bool[joints.Count];
		for ( int i = joints.Count - 1; i >= 0; i-- )
		{
			placed[i] = shares.ContainsKey( joints[i].Name ) || joints[i].Name.Equals( tiltJoint, StringComparison.OrdinalIgnoreCase ) || holdsParts[i];
			if ( joints[i].Parent >= 0 && (holdsParts[i] || parts.Contains( joints[i].Name )) )
				holdsParts[joints[i].Parent] = true;
		}
		var turned = new int[joints.Count];
		for ( int i = 0; i < joints.Count; i++ )
		{
			turned[i] = joints[i].Parent < 0 ? -1 : turned[joints[i].Parent];
			if ( shares.Count == 0 && tiltJoint is null || !placed[i] )
				continue;
			lookJoints.Add( new LookJoint( joints[i].Name, shares.GetValueOrDefault( joints[i].Name ), turned[i] ) );
			turned[i] = lookJoints.Count - 1;
		}
		lookDeltas = new Transform[lookJoints.Count];
		Angles Of( string key, string otherwise ) => Doom3EntityEvents.Vector( Key( key ) ?? otherwise ) is var v ? new Angles( v.x, v.y, v.z ) : default;
		(lookMin, lookMax) = (Of( "look_min", "-80 -75 0" ), Of( "look_max", "80 75 0" ));
		(eyesMin, eyesMax) = (Of( "eye_turn_min", "-10 -30 0" ), Of( "eye_turn_max", "10 30 0" ));
		eyesBelow = Number( "eye_verticle_offset", 5 );
		eyeRate = Number( "eye_focus_rate", 0.5f );
		headRate = Number( "head_focus_rate", 0.1f );
		alignTime = Number( "focus_align_time", 1 ) * 1000;
		focusJoint = Key( "bone_focus" ) is { Length: > 0 } named ? named : null;
	}

	/// <summary>
	/// Whether <see cref="PlaceLook"/> has anything to do, on this machine. Killing one doesn't end its look at once: the
	/// game's turns back by itself (Killed, 0x100bc640, leaves it alone), but its ragdoll starts from where it looked and
	/// takes its joints from there (0x10004950, which clears the turns with 0x100d2d40), as the engine's does.
	/// </summary>
	internal bool Looks => (!IsDead || IsStill && looksAway) && IsShown && (lookJoints is null || lookJoints.Count > 0 || focusJoint is not null);

	/// <summary>Whether its head or its flying turns any of its joints now.</summary>
	bool IsTurned => lookAngles.pitch * lookAngles.pitch + lookAngles.yaw * lookAngles.yaw + lookAngles.roll * lookAngles.roll >= 0.0001f
		|| tiltJoint is not null && leanPitch * leanPitch + leanRoll * leanRoll >= 0.0001f;

	/// <summary>Turns its joints to where it looks, on every machine once its animation has posed them this frame.</summary>
	internal void PlaceLook( int now )
	{
		if ( !SetUp() )
			return;
		if ( lookJoints is null )
			SetUpLook();
		// 0x100b452a: its eyes are as high as the joint they're at.
		if ( script is not null && focusJoint is not null && TryGetHeadJoint( focusJoint, out var eyes ) )
			eyeHeight = eyes.z - WorldPosition.z;
		if ( lookJoints.Count == 0 )
			return;
		const int Frame = 16;
		int frame = now / Frame;
		// A clock that went back is another game's, as a loaded one's.
		int frames = lookedLast < 0 || frame < lookedLast ? 1 : Math.Min( frame - lookedLast, 30 );
		if ( frames > 0 )
		{
			var toward = LooksToward();
			if ( Focus != focusedLast )
			{
				focusedLast = Focus;
				if ( Focus is not null )
					(alignsAt, alignsUntil) = (now, now + 1000);
			}
			if ( lookedLast < 0 )
				focusAt = toward;
			for ( int i = 0; i < frames; i++ )
				TurnLook( toward, now );
			if ( tiltJoint is not null )
				Lean( frames );
			lookedLast = frame;
		}
		if ( !IsTurned )
		{
			if ( looksAway )
				Renderer.ClearPhysicsBones();
			looksAway = false;
			return;
		}
		looksAway = true;
		var body = Renderer.WorldTransform;
		for ( int i = 0; i < lookJoints.Count; i++ )
		{
			var joint = lookJoints[i];
			var before = joint.Parent < 0 ? global::Transform.Zero : lookDeltas[joint.Parent];
			if ( !Renderer.TryGetBoneTransformAnimation( joint.Name, out var animated ) || Renderer.Model.Bones.GetBone( joint.Name ) is not { } bone )
			{
				lookDeltas[i] = before;
				continue;
			}
			// As the body has them, turned about where each is now with all that's on it.
			var at = body.ToLocal( animated );
			var turned = before.ToWorld( at );
			turned.Rotation = Rotation.From( lookAngles.pitch * joint.Share.x, lookAngles.yaw * joint.Share.y, lookAngles.roll * joint.Share.z ) * turned.Rotation;
			if ( joint.Name.Equals( tiltJoint, StringComparison.OrdinalIgnoreCase ) )
				turned.Rotation = Rotation.From( leanPitch, 0, leanRoll ) * turned.Rotation;
			var by = turned.Rotation * at.Rotation.Inverse;
			lookDeltas[i] = new Transform( turned.Position - by * at.Position, by );
			Renderer.SetBoneTransform( bone, turned );
		}
	}

	/// <summary>A joint of its animations with where it looks added: that turns those that the joint is on.</summary>
	Transform TurnedByLook( string name, Transform joint )
	{
		if ( !looksAway )
			return joint;
		var joints = bodyModel.Mesh.Joints;
		int at = joints.Count - 1;
		while ( at >= 0 && !joints[at].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
			at--;
		for ( ; at >= 0; at = joints[at].Parent )
			for ( int i = 0; i < lookJoints.Count; i++ )
				if ( lookJoints[i].Name == joints[at].Name )
					return lookDeltas[i].ToWorld( joint );
		return joint;
	}

	bool TryGetHeadJoint( string name, out Vector3 at )
	{
		at = default;
		var renderer = headModel is not null && HeadRenderer.IsValid() ? HeadRenderer : Renderer;
		if ( !renderer.IsValid() || !renderer.TryGetBoneTransform( name, out var joint ) )
			return false;
		at = joint.Position;
		return true;
	}

	/// <summary>The point that its eyes are drawn to: somebody's eyes, or a little below them; straight ahead with nobody to look at.</summary>
	Vector3 LooksToward()
	{
		if ( Focus is not { IsValid: true } focus )
			return EyePosition + Rotation.FromYaw( WorldRotation.Yaw() ).Forward * 512;
		if ( FocusPlace is { } last )
			return last + Vector3.Down * eyesBelow;
		return Doom3Projectile.HitsActor( focus ) ? EyesOf( focus ) + Vector3.Down * eyesBelow : focus.WorldPosition;
	}

	/// <summary>
	/// A frame's turn: its eyes go there fast, and its head follows them slowly, at once if they can't turn that far, else
	/// once it has looked there for a while.
	/// </summary>
	void TurnLook( Vector3 toward, int now )
	{
		focusAt += (toward - focusAt) * eyeRate;
		var by = focusAt - WorldPosition;
		var fromEyes = Rotation.FromYaw( -WorldRotation.Yaw() ) * (focusAt - EyePosition);
		var away = new Angles( Rotation.LookAt( fromEyes ).Pitch(), AngleBetween( MathF.Atan2( by.y, by.x ).RadianToDegree(), WorldRotation.Yaw() ), 0 );
		var wanted = away - lookAngles;
		if ( wanted != eyeAngles )
		{
			eyeAngles = Within( wanted, eyesMin, eyesMax );
			var beyond = wanted - eyeAngles;
			bool strains = MathF.Abs( beyond.pitch ) > 0.1f || MathF.Abs( beyond.yaw ) > 0.1f || MathF.Abs( beyond.roll ) > 0.1f;
			alignsAt = strains ? now : AlignsAfter( now );
		}
		if ( MathF.Abs( away.yaw ) < 0.1f )
			alignsAt = now;
		if ( now >= alignsAt || now < alignsUntil )
		{
			alignsAt = AlignsAfter( now );
			lookGoal = Within( away, lookMin, lookMax );
		}
		lookAngles += (lookGoal - lookAngles) * headRate;
	}

	int AlignsAfter( int now ) => now + (int)((Random.Shared.NextSingle() + 1) * 0.5f * alignTime);

	static Angles Within( Angles a, Angles min, Angles max ) =>
		new( Math.Clamp( a.pitch, min.pitch, max.pitch ), Math.Clamp( a.yaw, min.yaw, max.yaw ), Math.Clamp( a.roll, min.roll, max.roll ) );
}
