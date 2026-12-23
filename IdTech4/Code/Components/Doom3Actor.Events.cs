using IdTech4.Actors;
using IdTech4.Formats;
using IdTech4.Scripting;

namespace IdTech4;

// What scripts ask of an actor (idAI's event table at 0x101e44d8 and idActor's at 0x101e22a0 in base gamex86.dll), and the
// commands of its animations' frames.
public sealed partial class Doom3Actor
{
	/// <summary>How far an enemy is when there's none (0x100c0ea0).</summary>
	const float NoEnemyRange = 1e30f;

	/// <summary>Where its enemy was when it was last known, which it faces rather than where the enemy is (+0x1404).</summary>
	Vector3 enemyAt;

	/// <summary>Whether it falls and collides (<c>animate_z</c> and the gravity and clip events).</summary>
	bool hasGravity = true, clips = true;

	/// <summary>A move that <c>saveMove</c> put away.</summary>
	(Facing Facing, ScriptEntity Faced, MoveStatus Status) savedMove;

	bool IDoom3ScriptEvents.OnScriptEvent( ref ScriptCall c )
	{
		if ( !Doom3EntitySync.IsAuthority || !SetUpHost() )
			return false;
		// Outside of its own thinking the animations it's given start with the frame being run.
		script.Now = Scripts.EventTime;
		bool answered = script.TryCall( ref c ) || TryCall( ref c );
		// While it thinks this is done once, at the end.
		if ( answered && lastThink != script.Now )
			Publish();
		return answered;
	}

	bool TryCall( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// ---- Who it sees: nobody, until it has senses.
			case "findEnemy":
			case "findEnemyAI":
			case "findEnemyInCombatNodes":
			case "heardSound":
			case "closestReachableEnemyOfEntity":
				c.Return( (ScriptEntity)null );
				return true;
			case "getEnemy":
				c.Return( enemy );
				return true;
			case "setEnemy":
				SetEnemy( c.Entity( 0 ) );
				return true;
			case "clearEnemy":
				ClearEnemy();
				return true;
			case "enemyRange":
				c.Return( EnemyObject is { } near ? WorldPosition.Distance( near.WorldPosition ) : NoEnemyRange );
				return true;
			case "enemyRange2D":
				c.Return( EnemyObject is { } around ? WorldPosition.WithZ( 0 ).Distance( around.WorldPosition.WithZ( 0 ) ) : NoEnemyRange );
				return true;
			case "getEnemyPos":
				c.Return( enemyAt );
				return true;
			// 0x100c24b0
			case "locateEnemy":
				if ( EnemyObject is { } located )
					enemyAt = located.WorldPosition;
				return true;
			// 0x10012090: whether anyone has it for an enemy.
			case "hasEnemies":
				c.Return( Doom3Actors.Get( Scene )?.HasEnemies( Entity.Script ) == true );
				return true;

			// ---- Where it goes: nowhere, which it's told as when there's no way there.
			case "moveStatus":
				c.Return( (float)moveStatus );
				return true;
			case "stopMove":
				StopMove( MoveStatus.Done );
				return true;
			// 0x100c0620, 0x100bf1d0, 0x100bf1f0, 0x100bf210, 0x100c05d0
			case "moveToEnemy":
			case "moveToEnemyHeight":
			case "moveOutOfRange":
			case "moveToAttackPosition":
			case "moveToCover":
				CannotMove( c.Name is "moveOutOfRange" or "moveToAttackPosition" ? c.Entity( 0 ) : enemy );
				return true;
			case "moveToEntity":
				CannotMove( c.Entity( 0 ) );
				return true;
			case "moveToPosition":
			case "slideTo":
			case "wander":
				CannotMove( Entity.Script );
				return true;
			// 0x100bf330: only waits while there's a move.
			case "waitMove":
				return true;
			// 0x100c1b80
			case "saveMove":
				savedMove = (facing, faced, moveStatus);
				return true;
			// 0x100c1ba0
			case "restoreMove":
				if ( savedMove.Facing == Facing.Nothing )
					StopMove( savedMove.Status );
				else
					Face( savedMove.Facing, savedMove.Faced );
				return true;
			// 0x100512c0: any of the path_corners it targets.
			case "randomPath":
				c.Return( Doom3EntityEvents.AnyTarget( Entity, x => x.SpawnClass == "idPathCorner" ) );
				return true;
			// 0x100c2000: any of its targets of a class.
			case "getRandomTarget":
			{
				var type = c.String( 0 );
				c.Return( Doom3EntityEvents.AnyTarget( Entity, x => type.Equals( x.Key( "classname" ), StringComparison.OrdinalIgnoreCase ) ) );
				return true;
			}
			// 0x100c1e10
			case "getClosestHiddenTarget" when enemy is null:
				c.Return( (ScriptEntity)null );
				return true;

			// ---- Where it faces
			case "faceEnemy":
				c.Return( Face( Facing.Enemy, null ) );
				return true;
			case "faceEntity":
				c.Return( Face( Facing.Entity, c.Entity( 0 ) ) );
				return true;
			case "facingIdeal":
				c.Return( IsFacingIdeal() );
				return true;
			case "turnTo":
				idealYaw = c.Float( 0 );
				IsFacingIdeal();
				return true;
			case "turnToPos":
				TurnToward( c.Vector( 0 ) );
				return true;
			// 0x100bf180
			case "turnToEntity":
				if ( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } to )
					TurnToward( to.WorldPosition );
				return true;
			case "getCurrentYaw":
				c.Return( yaw );
				return true;
			// 0x100bf500
			case "getTurnDelta":
				c.Return( turnRate == 0 ? 0 : new Angles( 0, idealYaw - yaw, 0 ).Normal.yaw );
				return true;
			case "getTurnRate":
				c.Return( turnRate );
				return true;
			case "setTurnRate":
				turnRate = c.Float( 0 );
				return true;
			// 0x100bf930, 0x100c23d0
			case "getAngles":
				c.Return( new Vector3( 0, yaw, 0 ) );
				return true;
			case "setAngles":
				SetYaw( idealYaw = c.Vector( 0 ).y );
				return true;

			// ---- How it moves and collides
			case "getMoveType":
				c.Return( (float)moveType );
				return true;
			// 0x100bf5c0: any other number is an error there.
			case "setMoveType":
				if ( c.Float( 0 ) is >= 0 and <= 4 )
					moveType = (MoveType)(int)c.Float( 0 );
				else
					Log.Warning( $"Doom 3: invalid movetype {c.Float( 0 )} for {Entity.EntityName}" );
				return true;
			case "enableGravity":
				hasGravity = true;
				return true;
			case "disableGravity":
				hasGravity = false;
				return true;
			case "enableClip":
				clips = true;
				return true;
			case "disableClip":
				clips = false;
				return true;
			case "allowHiddenMovement":
				allowsHiddenMovement = c.Bool( 0 );
				return true;
			// 0x100c0400
			case "canBecomeSolid":
				c.Return( HasRoom() );
				return true;
			// 0x100c04b0
			case "becomeSolid":
				IsNonSolid = false;
				ApplySolid();
				takesDamage = Whole( "noDamage" ) == 0;
				return true;
			// 0x100bf0a0
			case "becomeNonSolid":
				IsNonSolid = true;
				ApplySolid();
				takesDamage = false;
				return true;

			// ---- Its health
			case "getHealth":
				c.Return( (float)health );
				return true;
			// 0x100c0580: at 0 or less it takes itself for dead, but isn't killed.
			case "setHealth":
				health = (int)c.Float( 0 );
				takesDamage = true;
				SetFlag( "AI_DEAD", health <= 0 );
				if ( health > 0 && Monster is { } living )
					living.Health = health;
				return true;
			case "allowDamage":
				takesDamage = true;
				return true;
			case "ignoreDamage":
				takesDamage = false;
				return true;
			// 0x100bf960 posts <kill> (0x100c2460) for this frame.
			case "kill":
				Scripts.Post( this, 0, Doom3PostedEvents.Kill );
				return true;

			// ---- Thinking, and what's seen of it
			case "hide":
				Hide();
				return true;
			case "show":
				Show();
				return true;
			case "setNeverDormant":
				neverDormant = c.Bool( 0 );
				unseenSince = -1;
				return true;
			// 0x100c1b60: the thread that asks for it is done with this run.
			case "stopThinking":
				stopped = true;
				ScriptRuntime.Halt( c.Thread );
				return true;
			case "setSkin":
				SetSkin( c.String( 0 ) );
				return true;
			// 0x100bf4c0
			case "preBurn":
				HasNoShadow = true;
				ApplyShadow();
				return true;
			// 0x100bf4d0
			case "burn":
				Doom3ShaderParms.For( Entity )?.SetParm( BurnParm, script.Now * 0.001f );
				return true;
			// 0x100c1a50
			case "clearBurn":
				HasNoShadow = false;
				ApplyShadow();
				Doom3ShaderParms.For( Entity )?.SetParm( BurnParm, 0 );
				return true;
			case "footstep":
			case "leftFoot":
			case "rightFoot":
				Footstep();
				return true;
		}
		return false;
	}

	/// <summary>The shader parm that a burning monster's materials take the time it caught fire from.</summary>
	const int BurnParm = 7;

	GameObject EnemyObject => enemy is null ? null : Doom3EntityEvents.ObjectOf( enemy ) is { IsValid: true } go ? go : null;

	/// <summary>A move to somebody that can't be made: to nobody (StopMove( 3 )), or no way there (0x100b732e, 0x100b6fae).</summary>
	void CannotMove( ScriptEntity to )
	{
		StopMove( to is null ? MoveStatus.DestinationNotFound : MoveStatus.DestinationUnreachable );
		SetFlag( "AI_DEST_UNREACHABLE", to is not null );
	}

	/// <summary>faceEnemy (0x100b6d30) and faceEntity (0x100b6e20): it turns to them until told otherwise.</summary>
	bool Face( Facing what, ScriptEntity whom )
	{
		var go = what == Facing.Enemy ? EnemyObject : whom is null ? null : Doom3EntityEvents.ObjectOf( whom );
		if ( !go.IsValid() )
		{
			StopMove( MoveStatus.DestinationNotFound );
			return false;
		}
		TurnToward( what == Facing.Enemy ? enemyAt : go.WorldPosition );
		facing = what;
		faced = what == Facing.Entity ? whom : null;
		moveStatus = MoveStatus.Waiting;
		SetFlag( "AI_MOVE_DONE", true );
		SetFlag( "AI_FORWARD", false );
		SetFlag( "AI_DEST_UNREACHABLE", false );
		return true;
	}

	// ---- Skins

	/// <summary>The skin it was given while the game ran, or null for its own.</summary>
	[Sync( SyncFlags.FromHost ), Change( nameof( ApplySkin ) )] string Skin { get; set; }

	void SetSkin( string name )
	{
		Skin = name ?? "";
		ApplySkin();
	}

	void ApplySkin()
	{
		if ( Skin is null || !Renderer.IsValid() )
			return;
		var group = DeclName.Normalize( Skin );
		if ( group.StartsWith( "skins/" ) )
			group = group["skins/".Length..];
		Renderer.MaterialGroup = group.Length == 0 ? null : group;
		Components.Get<Doom3ShaderParms>()?.SkinChanged();
	}

	// ---- The commands of animations' frames

	/// <summary>
	/// What the animations' frames between two times do (0x100cf861). Those of attacks, jumps and walking on slopes do nothing:
	/// nothing starts such an animation yet.
	/// </summary>
	void RunCommands( int from, int to )
	{
		// Here rather than at the end, which one that throws doesn't get to.
		commands.Clear();
		bodyAnimator.Commands( from, to, commands );
		if ( headAnimator is not null )
			headAnimator.Commands( from, to, commands );
		foreach ( var command in commands )
		{
			if ( Doom3Entity.IsGone( GameObject ) )
				break;
			RunCommand( command );
		}
	}

	void RunCommand( FrameCommand command )
	{
		var argument = command.Arguments.Count > 0 ? command.Arguments[0] : "";
		switch ( command.Command )
		{
			case "sound": PlaySound( argument, 0 ); break;
			case "sound_voice": PlaySound( argument, 1 ); break;
			case "sound_voice2": PlaySound( argument, 2 ); break;
			case "sound_body": PlaySound( argument, 3 ); break;
			case "sound_body2": PlaySound( argument, 4 ); break;
			case "sound_body3": PlaySound( argument, 5 ); break;
			case "sound_weapon": PlaySound( argument, 6 ); break;
			case "sound_item": PlaySound( argument, 7 ); break;
			case "sound_global": PlaySound( argument, 0, SoundFlags.Global ); break;
			// 0x100b3e10: not a dead one, and with nobody to fight not one with no_idle_chatter.
			case "sound_chatter":
				if ( !IsDead && (enemy is not null || Whole( "no_idle_chatter" ) == 0) )
					PlaySound( argument, 1 );
				break;
			case "footstep" or "leftfoot" or "rightfoot":
				Footstep();
				break;
			case "fx":
				Doom3Fx.StartFx( Entity, argument );
				break;
			case "skin":
				SetSkin( argument.Equals( "none", StringComparison.OrdinalIgnoreCase ) ? "" : argument );
				break;
			// Whoever it's named, activated by this one.
			case "trigger":
				Doom3Entity.Activate( Scene, argument, GameObject, triggerGuis: true, signal: true );
				break;
			// A function of the scripts, given this one as its argument; a method of its script object.
			case "call":
			case "object_call":
				CallFromFrame( argument, command.Command == "object_call" );
				break;
			case "event":
				CallEvent( argument );
				break;
			case "enablegravity": hasGravity = true; break;
			case "disablegravity": hasGravity = false; break;
			case "enableclip": clips = true; break;
			case "disableclip": clips = false; break;
		}
	}

	void CallFromFrame( string name, bool isMethod )
	{
		var runtime = Scripts.RuntimeFor( Entity );
		var function = isMethod ? script.Entity.ObjectType?.FindMethod( name ) : runtime.Program.FindFunction( name );
		if ( function is null )
		{
			Log.Warning( $"Doom 3: Function '{name}' not found on entity '{Entity.EntityName}' for a frame command" );
			return;
		}
		ScriptValue[] arguments = !isMethod && function.Parameters.Length > 0 ? [ScriptValue.FromEntity( script.Entity )] : [];
		runtime.Call( function, isMethod ? script.Entity : null, arguments, Scripts.WorldOf( GameObject ) );
	}

	void CallEvent( string name )
	{
		var runtime = Scripts.RuntimeFor( Entity );
		if ( runtime.Program.FindEvent( name ) is not { Parameters.Length: 0 } found )
			return;
		var call = new ScriptCall { Runtime = runtime, Event = found, Target = script.Entity };
		((IScriptEventHandler)Entity).TryCall( ref call );
	}

	/// <summary>A sound shader, or the one that a <c>snd_*</c> key of its own names.</summary>
	void PlaySound( string name, int channel, SoundFlags flags = SoundFlags.None )
	{
		if ( name.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( Key( name ) is not { Length: > 0 } shader )
				return;
			name = shader;
		}
		Doom3SoundEmitter.For( Entity )?.StartShader( name, channel, flags );
	}

	/// <summary>0x10010cb0: by what it stands on, else <c>snd_footstep</c>.</summary>
	void Footstep()
	{
		if ( !onGround )
			return;
		PlaySound( floorType is { Length: > 0 } && Key( $"snd_footstep_{floorType}" ) is { Length: > 0 } ? $"snd_footstep_{floorType}" : "snd_footstep", 3 );
	}
}
