using IdTech4.Actors;
using IdTech4.Scripting;

namespace IdTech4;

// Talking to a character and getting in its way, and what else only the scripts of characters ask of an actor: how far it
// is to walk between places, and going limp (idAI's and idActor's in base gamex86.dll).
public sealed partial class Doom3Actor
{
	/// <summary>Whether it can be talked to (doom_defs.script's TALK_*, +0x1244): never, as it's dead, now, or as it's busy.</summary>
	const int TalkNever = 0, TalkDead = 1, TalkOk = 2, TalkBusy = 3;

	/// <summary>What its script last said of that, for the players' machines.</summary>
	[Sync( SyncFlags.FromHost )] int TalkState { get; set; }

	/// <summary>Whom it's talking to (+0x1248).</summary>
	ScriptEntity talkTarget;

	/// <summary>Whether a player who looks at it is told its name, and whether they can talk to it now (0x100b2850).</summary>
	internal bool HasName => TalkState >= TalkOk && !IsDead && Entity is { IsHidden: false };
	internal bool TakesTalk => TalkState == TalkOk && HasName;

	/// <summary>What a player is told who looks at it (0x10071fec).</summary>
	internal string DisplayedName => Key( "npc_name" ) is { Length: > 0 } name ? name : "Joe";

	internal IdTech4Mount Game => Entity?.Game;

	/// <summary>0x100bcf20: one without a name never talks.</summary>
	void SetUpTalk() => TalkState = string.IsNullOrEmpty( Key( "npc_name" ) ) ? TalkNever : Whole( "talks" ) != 0 ? TalkOk : TalkBusy;

	/// <summary>
	/// The player who looks at it wants to talk to it (see <see cref="Doom3Talk"/>): whoever that is, not only the game's
	/// one player. They have to be about as near as the look reaches, as the host sees them.
	/// </summary>
	[Rpc.Host]
	internal void AskToTalk()
	{
		var caller = Rpc.Caller;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( player.IsValid() && (caller is null || player.Network.Owner == caller) )
			{
				var eye = player.EyePosition;
				if ( Bounds.ClosestPoint( eye ).Distance( eye ) < Doom3Talk.Range * 2 )
					TalkTo( player.GameObject );
				return;
			}
	}

	/// <summary>0x100b27d0: its script finds out by the flag in its next frame.</summary>
	void TalkTo( GameObject player )
	{
		if ( !SetUpHost() || !TakesTalk || Scripts.Players.EntityOf( player ) is not { } who )
			return;
		talkTarget = who;
		SetFlag( "AI_TALK", true );
	}

	// ---- In a player's way

	/// <summary>
	/// A player walks into it this frame, on the host (idAI's touch, 0x100bfbb0, which only the player's move sends, 0x10071480):
	/// one that has nobody to fight and is the player's enemy turns on them; every other one's script may have it step aside.
	/// </summary>
	internal void PushedBy( GameObject player )
	{
		if ( IsDead || !SetUpHost() || Scripts.Players.EntityOf( player ) is not { } who )
			return;
		if ( enemy is null && (ReactionTo( who ) & Attacks) != 0 )
			Activate( player );
		if ( script.Started )
			SetFlag( pushedField, true );
	}

	/// <summary>Whether it stands in anyone's way.</summary>
	internal bool IsInTheWay => !IsDead && Hull.IsValid() && Hull.Enabled;

	// ---- How far it is

	/// <summary>
	/// How far it is to walk from one place to another, or -1 for no way (0x100af630); without areas as the crow flies. The
	/// game counts the time that takes in its areas, which goes with how far it is: the scripts only compare two of them.
	/// </summary>
	float TravelDistance( Vector3 from, Vector3 to ) => FindWay( from, to, triedWay ) switch
	{
		Doom3Navigation.Answer.NoWay => -1,
		Doom3Navigation.Answer.NoMesh => from.WithZ( 0 ).Distance( to.WithZ( 0 ) ),
		_ => LengthOf( from, triedWay ),
	};

	/// <summary>A place moved to where it could stand, if that isn't far; else as it is (0x100bf990).</summary>
	Vector3 PushIntoAreas( Vector3 place )
	{
		if ( Doom3Navigation.Get( Scene ) is not { HasMesh: true } )
			return place;
		const float Across = 128;
		return Scene.NavMesh.GetClosestPoint( BBox.FromPositionAndSize( place, new Vector3( Across, Across, StepHeight * 4 ) ) ) is { } there ? there.WithZ( place.z ) : place;
	}

	// ---- Going limp

	/// <summary>
	/// It falls down as a ragdoll though nobody killed it (0x100bf0e0, 0x10012570), and drops what it does then. To its
	/// script it isn't dead, but nobody can talk to it or hurt it any more. Gives whether it's a ragdoll now.
	/// </summary>
	bool GoLimp()
	{
		if ( IsDead )
			return !isBodiless;
		if ( !HasRagdoll || Monster is not { } npc )
			return false;
		moveType = MoveType.Dead;
		StopMove( MoveStatus.Done );
		ClearEnemy();
		takesDamage = false;
		IsDead = true;
		Drop();
		Publish();
		npc.MakeCorpse();
		return true;
	}

	bool TryCallTalk( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// 0x100bf390
			case "setTalkState":
				if ( c.Float( 0 ) is >= TalkNever and <= TalkBusy )
					TalkState = (int)c.Float( 0 );
				else
					Log.Warning( $"Doom 3: Invalid talk state ({(int)c.Float( 0 )}) for {Entity.EntityName}" );
				return true;
			// 0x100c0e60
			case "getTalkTarget":
				c.Return( talkTarget );
				return true;
			// 0x100c0dd0
			case "setTalkTarget":
				talkTarget = c.Entity( 0 );
				SetFlag( "AI_TALK", talkTarget is not null );
				return true;
			// 0x10012270: the head is no entity here. Scripts only ask whether there is one, and stop its sound, which is
			// this one's own.
			case "getHead":
				c.Return( headAnimator is null ? null : Entity.Script );
				return true;

			// 0x10012170
			case "closestEnemyToPoint":
				c.Return( Doom3Actors.Get( Scene )?.ClosestEnemy( Entity.Script, c.Vector( 0 ) ) );
				return true;
			// 0x1001cd80
			case "distanceToPoint":
				c.Return( WorldPosition.Distance( c.Vector( 0 ) ) );
				return true;
			case "travelDistanceToPoint":
				c.Return( TravelDistance( WorldPosition, c.Vector( 0 ) ) );
				return true;
			case "travelDistanceToEntity":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } goal ? TravelDistance( WorldPosition, goal.WorldPosition ) : -1 );
				return true;
			case "travelDistanceBetweenPoints":
				c.Return( TravelDistance( c.Vector( 0 ), c.Vector( 1 ) ) );
				return true;
			case "travelDistanceBetweenEntities":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } one && Doom3EntityEvents.ObjectOf( c.Entity( 1 ) ) is { IsValid: true } two
					? TravelDistance( one.WorldPosition, two.WorldPosition ) : -1 );
				return true;
			case "pushPointIntoAAS":
				c.Return( PushIntoAreas( c.Vector( 0 ) ) );
				return true;

			case "becomeRagdoll":
				c.Return( GoLimp() );
				return true;
		}
		return false;
	}
}
