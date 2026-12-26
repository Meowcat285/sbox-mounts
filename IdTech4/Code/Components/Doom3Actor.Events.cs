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

	/// <summary>Whether <c>waitMove</c> waits on.</summary>
	bool IDoom3ScriptEvents.IsScriptBusy => move.Command != MoveCommand.None;

	/// <summary>Only that: nothing waits for an actor by <c>sys.waitFor</c>.</summary>
	bool IDoom3ScriptEvents.StartScriptWait() => false;

	bool IDoom3ScriptEvents.OnScriptEvent( ref ScriptCall c )
	{
		if ( !Doom3EntitySync.IsAuthority || !SetUpHost() )
			return false;
		// Outside of its own thinking the animations it's given start with the frame being run.
		script.Now = Scripts.EventTime;
		bool answered = script.TryCall( ref c ) || TryCall( ref c ) || TryCallSenses( ref c ) || TryCallMove( ref c ) || TryCallAttack( ref c ) || TryCallLook( ref c )
			|| TryCallTalk( ref c ) || TryCallBoss( ref c );
		// While it thinks this is done once, at the end.
		if ( answered && lastThink != script.Now )
			Publish();
		return answered;
	}

	bool TryCall( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// ---- Its enemy
			case "getEnemy":
				c.Return( enemy );
				return true;
			case "setEnemy":
				// The $player1 that a map's script sets on one of those (map_erebus6_berzerk) is its own scripts' too.
				SetEnemy( c.Entity( 0 )?.Handler is Doom3PlayerScript && Doom3PlayerScript.IsNearestFor( c.Target ) && c.Thread.Self != c.Target
					? NearestPlayer() ?? c.Entity( 0 ) : c.Entity( 0 ) );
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
				if ( Doom3Actors.Get( Scene )?.Thinking is { } teller && teller != this )
					HearOfEnemy( teller );
				if ( EnemyObject is { } located )
				{
					enemyReachableAt = StandsAt( located ) ?? FloorUnder( located ) ?? enemyReachableAt;
					KnowEnemy( located );
				}
				return true;
			// 0x10012090: whether anyone has it for an enemy.
			case "hasEnemies":
				c.Return( Doom3Actors.Get( Scene )?.HasEnemies( Entity.Script ) == true );
				return true;
			case "nextEnemy":
				c.Return( Doom3Actors.Get( Scene )?.NextEnemy( Entity.Script, c.Entity( 0 ) ) );
				return true;

			// ---- Where it could go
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

			// ---- Where it faces
			case "faceEnemy":
				c.Return( Face( MoveCommand.FaceEnemy, null ) );
				return true;
			case "faceEntity":
				c.Return( Face( MoveCommand.FaceEntity, c.Entity( 0 ) ) );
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
			// 0x100c0580: at 0 or less it takes itself for dead, but isn't killed. With more a dead one is alive again.
			case "setHealth":
				health = (int)c.Float( 0 );
				if ( IsDead && health > 0 )
					Revive();
				takesDamage = true;
				SetFlag( "AI_DEAD", health <= 0 );
				if ( health > 0 && Monster is { } living )
					living.Health = health;
				return true;
			case "stopRagdoll":
				StopRagdoll();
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
				SmokeAsItBurns();
				return true;
			case "setSmokeVisibility":
				SetSmokeVisibility( (int)c.Float( 0 ), c.Bool( 1 ) );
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

	/// <summary>faceEnemy (0x100b6d30) and faceEntity (0x100b6e20): it turns to them until told otherwise.</summary>
	bool Face( MoveCommand what, ScriptEntity whom )
	{
		var go = what == MoveCommand.FaceEnemy ? EnemyObject : Doom3EntityEvents.ObjectOf( whom );
		if ( !go.IsValid() )
			return NotFound();
		TurnToward( what == MoveCommand.FaceEnemy ? enemyAt : go.WorldPosition );
		(move.Command, move.Goal, move.Status) = (what, what == MoveCommand.FaceEntity ? whom : enemy, MoveStatus.Waiting);
		move.Destination = WorldPosition;
		SetFlag( moveDoneField, true );
		SetFlag( forwardField, false );
		SetFlag( unreachableField, false );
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
	/// What the animations' frames between two times do (0x100cf861). The game's ragdoll clears its body's animations as it
	/// starts (idAF's Start, 0x100026a6), so a volley ends with whoever fires it. Here they stay, as clients pose the ragdoll
	/// from them, and only do nothing any more.
	/// </summary>
	void RunCommands( int from, int to )
	{
		// Here rather than at the end, which one that throws doesn't get to.
		commands.Clear();
		if ( !IsDead || !HasRagdoll )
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
			// 0x100b3e10: not a dead one, and with nobody to fight not one with no_idle_chatter.
			case "sound_chatter":
				if ( !IsDead && (enemy is not null || Whole( "no_idle_chatter" ) == 0) )
					PlaySound( argument, 1 );
				break;
			case "footstep" or "leftfoot" or "rightfoot":
				Footstep();
				break;
			case "skin":
				SetSkin( argument.Equals( "none", StringComparison.OrdinalIgnoreCase ) ? "" : argument );
				break;
			case "enablegravity": hasGravity = true; break;
			case "disablegravity": hasGravity = false; break;
			case "enableclip": clips = true; break;
			case "disableclip": clips = false; break;
			case "melee": AttackByHand( argument ); break;
			case "direct_damage":
				if ( EnemyObject is { } hurt )
					DamageDirectly( argument, hurt );
				break;
			case "attack_begin": BeginTouchAttack( argument ); break;
			case "attack_end": EndTouchAttack(); break;
			case "muzzle_flash": FlashMuzzle(); break;
			case "create_missile": HoldMissile( argument ); break;
			case "launch_missile": FireAt( argument, enemy, true ); break;
			case "fire_missile_at_target":
				FireAt( argument, Scripts.Find( command.Arguments.Count > 1 ? command.Arguments[1] : "", GameObject )?.Script, false );
				break;
			case "triggersmokeparticle": RestartSmoke( argument ); break;
			case "jump": SetFlag( "AI_JUMP", true ); break;
			case "enableeyefocus": movesEyes = true; break;
			case "disableeyefocus": movesEyes = false; break;
			// These three are idAI's own events in Resurrection of Evil (d3xp 0x10207018): nothing else that's animated has them.
			case "start_emitter" when command.Arguments.Count > 2:
				StartEmitter( argument, command.Arguments[1], command.Arguments[2] );
				break;
			case "stop_emitter": StopEmitter( argument ); break;
			// 0x100cc2c0: at the joint, but bound to the monster itself.
			case "trigger_fx" when command.Arguments.Count > 1:
				Doom3Fx.StartFx( Entity, command.Arguments[1], TryGetJointNow( argument, out var joint ) ? joint : WorldTransform );
				break;
			default: Doom3FrameCommands.Run( Entity, command ); break;
		}
	}

	void PlaySound( string name, int channel ) => Doom3FrameCommands.PlaySound( Entity, name, channel );

	/// <summary>0x10010cb0: by what it stands on, else <c>snd_footstep</c>.</summary>
	void Footstep()
	{
		if ( !onGround )
			return;
		PlaySound( floorType is { Length: > 0 } && Key( $"snd_footstep_{floorType}" ) is { Length: > 0 } ? $"snd_footstep_{floorType}" : "snd_footstep", 3 );
	}
}
