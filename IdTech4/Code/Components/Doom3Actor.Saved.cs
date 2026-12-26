using IdTech4.Actors;
using IdTech4.Scripting;
using System.Text.Json.Nodes;

namespace IdTech4;

// What a save of the map keeps of an actor. Its script object's fields and its threads are among the scripts' state, where
// it finds its threads by their numbers (ActorScript.OwnThread).
public sealed partial class Doom3Actor
{
	string IDoom3Saved.StateName => "actor";

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		// Set up as it would be by its first frame, which the save's state then replaces.
		if ( !SetUpHost() )
			return;
		// A save from before monsters had a state has none: they start as the map has them.
		if ( !state.Has( "set", true ) )
			return;

		bool dead = state.Value( "dead", IsDead );
		int savedHealth = state.Value( "health", health );
		bool hurtable = state.Value( "hurtable", takesDamage );
		int nextPain = state.Value( "nextPain", painDebounce );
		int savedScene = state.Value( "scene", scene );
		bool stops = state.Value( "stopped", stopped );
		bool moves = state.Value( "movesHidden", allowsHiddenMovement );
		bool stays = state.Value( "neverDormant", neverDormant );
		bool woke = state.Value( "awakened", awakened );
		int unseen = state.Value( "unseenSince", unseenSince + 1 ) - 1;
		int moveKind = state.Value( "moveType", (int)moveType );
		var fights = Known( state, "enemy", enemy );
		var fightsAt = state.Value( "enemyAt", enemyAt );
		// A save from before they walked has the first three fields of each, by the same names and numbers.
		bool walks = state.Has( "walks", true );
		var going = KeepMove( state, "", move, "moveStatus", "facing", "faced", walks );
		var put = KeepMove( state, "put", savedMove, "putStatus", "putFacing", "putFaced", walks );
		float savedYaw = state.Value( "yaw", yaw ), ideal = state.Value( "idealYaw", idealYaw );
		float turning = state.Value( "turnSpeed", turnSpeed ), rate = state.Value( "turnRate", turnRate );
		bool falls = state.Value( "gravity", hasGravity ), collides = state.Value( "clips", clips ), stands = state.Value( "onGround", onGround );
		float falling = state.Value( "fallSpeed", fallSpeed );
		bool nonSolid = state.Value( "nonSolid", IsNonSolid ), noShadow = state.Value( "noShadow", HasNoShadow );
		var skin = state.Value( "skin", Skin );
		int blinks = state.Value( "nextBlink", nextBlink ), speaks = state.Value( "nextChatter", nextChatter );
		if ( walks )
			KeepWalk( state );
		KeepAttack( state );
		KeepBoss( state );
		// Of a save from before anyone talked, as its keys have it.
		TalkState = state.Value( "talkState", TalkState );
		talkTarget = Known( state, "talksTo", talkTarget );

		KeepScript( state );
		KeepAnimations( state, "body", bodyAnimator );
		if ( headAnimator is not null )
			KeepAnimations( state, "head", headAnimator );
		bool bodiless = state.Value( "bodiless", isBodiless );
		var bodies = state.List( "ragdoll", IsDead ? RagdollBodies() : null, WriteBody, ReadBody );
		if ( !state.IsReading )
			return;

		(health, takesDamage, painDebounce) = (savedHealth, hurtable, nextPain);
		(scene, stopped, allowsHiddenMovement, neverDormant) = (savedScene, stops, moves, stays);
		(awakened, unseenSince) = (woke, unseen);
		(moveType, move, savedMove) = ((MoveType)moveKind, going, put);
		(enemy, enemyAt) = (fights, fightsAt);
		if ( !walks )
		{
			enemyGoal = enemyReachableAt = enemyAt;
			enemyEyes = EnemyObject is { } fought ? EyesOf( fought ) - fought.WorldPosition : default;
		}
		(lastNearAreas, lastNearAreasAt) = (EnemyObject, enemyReachableAt);
		// The ways are looked for again from where it is.
		moveWay.Made = enemyWay.Made = int.MinValue / 2;
		(obstacle, roundUntil, nextLook) = (null, 0, 0);
		couldHitAt = -1;
		(yaw, idealYaw, turnSpeed, turnRate) = (savedYaw, ideal, turning, rate);
		(hasGravity, clips, onGround, fallSpeed, floor) = (falls, collides, stands, falling, null);
		if ( script.Started )
			FindFields();
		SetChatter();
		(nextBlink, nextChatter) = (blinks, speaks);
		IsNonSolid = nonSolid;
		ApplySolid();
		HasNoShadow = noShadow;
		ApplyShadow();
		if ( skin is not null )
			SetSkin( skin );
		if ( !dead )
		{
			if ( Monster is { } npc && health > 0 )
				npc.Health = health;
			Publish();
			return;
		}
		// It's drawn as its body lies, so what it died in doesn't matter to one that has a ragdoll.
		bodyModel.Pose( Renderer, bodyAnimator.Channels, script.Now, bodyParameters );
		IsDead = true;
		RemoveAttachments();
		Publish();
		Monster?.MakeCorpse();
		if ( bodiless )
			StopRagdoll();
		else
			PlaceRagdoll( bodies );
	}

	/// <summary>A move, whose fields' names start with a prefix but for three that older saves have too.</summary>
	ActorMove KeepMove( Doom3StateFields state, string prefix, ActorMove kept, string status, string command, string goal, bool isWhole )
	{
		kept.Status = (MoveStatus)state.Value( status, (int)kept.Status );
		kept.Command = (MoveCommand)state.Value( command, (int)kept.Command );
		kept.Goal = Known( state, goal, kept.Goal );
		if ( !isWhole )
			return new ActorMove { Status = kept.Status, Command = kept.Command, Goal = kept.Goal, Destination = WorldPosition };
		kept.Destination = state.Value( $"{prefix}MoveTo", kept.Destination );
		kept.Direction = state.Value( $"{prefix}MoveBy", kept.Direction );
		kept.Started = state.Value( $"{prefix}MoveStart", kept.Started );
		kept.Duration = state.Value( $"{prefix}MoveTime", kept.Duration );
		kept.Range = state.Value( $"{prefix}MoveRange", kept.Range );
		kept.WanderYaw = state.Value( $"{prefix}WanderYaw", kept.WanderYaw );
		kept.NextWander = state.Value( $"{prefix}NextWander", kept.NextWander );
		kept.Animation = state.Value( $"{prefix}MoveAnim", kept.Animation );
		kept.Speed = state.Value( $"{prefix}MoveSpeed", kept.Speed );
		if ( state.IsReading )
			kept.GoalAt = null;
		// One that went to somebody whom a save can't name has nobody to go to.
		if ( state.IsReading && kept.Goal is null && kept.Command is MoveCommand.FaceEnemy or MoveCommand.FaceEntity or MoveCommand.ToEnemy or MoveCommand.ToEntity )
			kept = new ActorMove { Status = MoveStatus.DestinationNotFound, Destination = kept.Destination };
		return kept;
	}

	/// <summary>What else it knows of its enemy and of getting on.</summary>
	void KeepWalk( Doom3StateFields state )
	{
		enemyEyes = state.Value( "enemyEyes", enemyEyes );
		enemyReachableAt = state.Value( "enemyReachable", enemyReachableAt );
		enemyGoal = state.Value( "enemyGoal", enemyGoal );
		wakesByLight = state.Value( "wakesByLight", wakesByLight );
		allowsMovement = !state.Value( "staysPut", !allowsMovement );
		lastMoveOrigin = state.Value( "gotOnFrom", lastMoveOrigin );
		lastMoveTime = state.Value( "gotOnAt", lastMoveTime );
		lastAttackTime = state.Value( "attackedAt", lastAttackTime );
		lastVelocity = state.Value( "velocity", lastVelocity );
		flySpeed = state.Value( "flySpeed", flySpeed );
		flyOffset = state.Value( "flyOffset", flyOffset );
		stoppedUntil = state.Value( "stoppedUntil", stoppedUntil );
		animTurnAngles = state.Value( "animTurn", animTurnAngles );
		animTurnAmount = state.Value( "animTurnAmount", animTurnAmount );
		animTurnYaw = state.Value( "animTurnYaw", animTurnYaw );
	}

	/// <summary>What it does with its hands, its missile and its eyes. A save from before it could fight has none of these.</summary>
	void KeepAttack( Doom3StateFields state )
	{
		owner = Known( state, "owner", owner );
		touchAttack = state.Value( "touchAttack", touchAttack );
		HeldAt = state.Value( "heldAt", HeldAt );
		lookedAt = Known( state, "lookedAt", lookedAt );
		looksUntil = state.Value( "looksUntil", looksUntil );
		turnsJoints = !state.Value( "stiff", !turnsJoints );
		movesEyes = !state.Value( "stares", !movesEyes );
		// A save from before it smoked has none: it's as it spawned.
		if ( state.List( "smokes", SmokeTimes, x => JsonValue.Create( x ), x => (int)x ) is { } times && state.IsReading )
		{
			SmokeTimes.Clear();
			foreach ( int time in times )
				SmokeTimes.Add( time );
		}
	}

	/// <summary>What its script has changed of how it's hurt and what it has going on it.</summary>
	void KeepBoss( Doom3StateFields state )
	{
		damageCap = state.Value( "damageCap", damageCap + 1 ) - 1;
		ignoresObstacles = state.Value( "ignoresObstacles", ignoresObstacles );
		var scales = state.List( "zoneScales", scalesChanged ? zones : null, x => new JsonArray( x.Key, x.Value.Zone, x.Value.Scale ),
			x => new KeyValuePair<string, (string Zone, float Scale)>( (string)x[0], ((string)x[1], (float)x[2]) ) );
		var going = state.List( "emitters", emitters.Count > 0 ? emitters : null, x => new JsonArray( x.Key, x.Value ),
			x => new KeyValuePair<string, int>( (string)x[0], (int)x[1] ) );
		if ( !state.IsReading )
			return;
		scalesChanged = scales is not null;
		foreach ( var (joint, zone) in scales ?? [] )
			zones[joint] = zone;
		emitters.Clear();
		foreach ( var (name, number) in going ?? [] )
			emitters[name] = number;
	}

	/// <summary>An entity that it knows, by its number; null for one that's not there any more.</summary>
	ScriptEntity Known( Doom3StateFields state, string name, ScriptEntity entity )
	{
		int number = state.Value( name, entity?.Handler switch
		{
			Doom3PlayerScript player => Doom3PlayerScript.SaveNumberBase + player.Slot,
			Doom3Entity { Number: > 0 } other when !Doom3Spawner.IsOwn( other ) => other.Number,
			_ => 0,
		} );
		if ( !state.IsReading )
			return entity;
		return Doom3PlayerScript.IsSaveNumber( number ) ? Scripts.Players.FromSave( number )
			: number > 0 ? Doom3EntitySync.Get( Scene )?.EntityOf( number )?.Script : null;
	}

	void KeepScript( Doom3StateFields state )
	{
		bool started = state.Value( "started", script.Started );
		var current = state.Value( "state", script.State );
		var ideal = state.Value( "idealState", script.IdealState );
		var waits = state.Value( "waitsFor", script.WaitsFor );
		// A save from before anything else waited has no other: its thread is held.
		bool held = !state.Value( "waitsFreely", script.WaitsFor.Length > 0 && !script.IsHeld );
		var prefix = state.Value( "prefix", script.Prefix );
		var pain = state.Value( "painAnim", script.PainAnimation );
		bool allows = state.Value( "allowPain", script.AllowPain );
		int until = state.Value( "noPainUntil", script.NoPainUntil );
		int now = state.Value( "now", script.Now );
		int thread = state.Value( "thread", script.Main.Number );
		if ( state.IsReading )
		{
			(script.Started, script.State, script.IdealState, script.WaitsFor) = (started, current ?? "", ideal, waits ?? "");
			script.IsHeld = held;
			(script.Prefix, script.PainAnimation, script.AllowPain, script.NoPainUntil, script.Now) = (prefix ?? "", pain ?? "", allows, until, now);
			script.Main.Number = thread;
		}
		for ( int i = ActorAnimator.Torso; i <= ActorAnimator.Head; i++ )
		{
			var channel = script.Channels[i];
			var name = state.Value( $"state{i}", channel.State );
			bool idle = state.Value( $"idle{i}", channel.Idle ), disabled = state.Value( $"disabled{i}", channel.Disabled );
			int blend = state.Value( $"blend{i}", channel.Blend ), last = state.Value( $"lastBlend{i}", channel.LastBlend );
			int number = state.Value( $"thread{i}", channel.Number );
			if ( !state.IsReading )
				continue;
			(channel.State, channel.Idle, channel.Disabled, channel.Blend, channel.LastBlend) = (name ?? "", idle, disabled, blend, last);
			channel.Number = number;
		}
	}

	/// <summary>
	/// What's on each channel, an animation by its name: which number it has may change with the game's files. One that isn't
	/// there any more is left out.
	/// </summary>
	static void KeepAnimations( Doom3StateFields state, string name, ActorAnimator animator )
	{
		for ( int channel = 0; channel < ActorAnimator.ChannelCount; channel++ )
		{
			var playing = animator.Channels[channel];
			var blends = state.List( $"{name}{channel}", playing == default ? null : Enumerable.Range( 0, ActorChannel.Count ).Select( x => playing[x] ),
				x => new JsonArray( animator.ClipOf( x )?.Name ?? "", x.Start, x.End, x.FadeStart, x.FadeTime, x.From, x.To, x.IsCopy, x.Side ),
				x => new ActorBlend
				{
					Clip = ClipCalled( animator, (string)x[0] ), Start = (int)x[1], End = (int)x[2], FadeStart = (int)x[3], FadeTime = (int)x[4],
					From = (float)x[5], To = (float)x[6], IsCopy = (bool)x[7], Side = x is JsonArray { Count: > 8 } ? (float)x[8] : 0,
				} );
			if ( !state.IsReading )
				continue;
			var read = new ActorChannel();
			for ( int i = 0; i < Math.Min( blends?.Count ?? 0, ActorChannel.Count ); i++ )
				read[i] = blends[i].Clip > 0 ? blends[i] : default;
			animator.Channels[channel] = read;
		}
	}

	static int ClipCalled( ActorAnimator animator, string name )
	{
		for ( int i = 0; i < animator.Clips.Count; i++ )
			if ( animator.Clips[i].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
				return i + 1;
		return 0;
	}

	// ---- Its ragdoll

	readonly record struct RagdollBody( Vector3 Position, Rotation Rotation, Vector3 Velocity, Vector3 Spin );

	IEnumerable<RagdollBody> RagdollBodies() => Components.Get<ModelPhysics>( FindMode.EverythingInSelf )?.Bodies
		.Select( x => x.Component.IsValid() ? new RagdollBody( x.Component.WorldPosition, x.Component.WorldRotation, x.Component.Velocity, x.Component.AngularVelocity ) : default );

	static JsonNode WriteBody( RagdollBody body ) => new JsonArray( Doom3StateFields.Json( body.Position ), Doom3StateFields.Json( body.Rotation ),
		Doom3StateFields.Json( body.Velocity ), Doom3StateFields.Json( body.Spin ) );

	static RagdollBody ReadBody( JsonNode json ) => new( Doom3StateFields.VectorOf( json[0] ), Doom3StateFields.RotationOf( json[1] ),
		Doom3StateFields.VectorOf( json[2] ), Doom3StateFields.VectorOf( json[3] ) );

	/// <summary>Has its ragdoll lie as it did, if it still has the same bodies.</summary>
	void PlaceRagdoll( List<RagdollBody> saved )
	{
		if ( saved is null || Components.Get<ModelPhysics>( FindMode.EverythingInSelf ) is not { } physics || physics.Bodies.Count != saved.Count )
			return;
		for ( int i = 0; i < saved.Count; i++ )
		{
			if ( physics.Bodies[i].Component is not { IsValid: true } body )
				continue;
			body.WorldTransform = new Transform( saved[i].Position, saved[i].Rotation, body.WorldScale );
			if ( body.PhysicsBody.IsValid() )
				body.PhysicsBody.Transform = new Transform( saved[i].Position, saved[i].Rotation );
			body.Velocity = saved[i].Velocity;
			body.AngularVelocity = saved[i].Spin;
		}
	}
}
