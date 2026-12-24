using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace IdTech4;

/// <summary>
/// A living monster or character of a map (idAI) as an NPC of the engine, so that weapons, damage numbers, kill notices and
/// other NPCs take it for one. What it does is <see cref="Doom3Actor"/>'s, in the game's frames; this only passes hits and
/// death on to it. It goes when the monster dies, and the actor stays with the body.
/// </summary>
[Title( "Doom 3 Monster" ), Category( "Doom 3" ), Icon( "pest_control" )]
public sealed class Doom3Monster : BaseNpc
{
	Doom3Actor actor;
	Doom3Actor Actor => actor.IsValid() ? actor : actor = Components.Get<Doom3Actor>( FindMode.EverythingInSelf );

	/// <summary>
	/// The game's teams are numbers, of which the player's is 0: characters on it are allies, everything else is a monster.
	/// </summary>
	public override string Faction => Actor is { Team: 0 } ? Factions.Ally : Factions.Monster;

	/// <summary>Its actor turns its body, and its animations' frames say when it steps.</summary>
	protected override void OnAwake()
	{
		base.OnAwake();
		if ( Animation.IsValid() )
			(Animation.TurnsBody, Animation.EnableFootstepSounds) = (false, false);
	}

	/// <summary>Nothing: it thinks in the game's frames (<see cref="Doom3Actors"/>), not once per drawn frame.</summary>
	protected override void Think()
	{
	}

	protected override void OnDamaging( IDamageable.DamageEvent e ) => Actor?.Damaging( e );

	protected override void OnDamaged( IDamageable.DamageEvent e ) => Actor?.Damaged( e );

	protected override void OnDeath( IDamageable.DeathEvent e )
	{
		Actor?.Killed( e );
		base.OnDeath( e );
	}

	/// <summary>
	/// Its own body as the ragdoll, if its entityDef has one (<c>ragdoll</c>). Without one the body stays as it is, for its
	/// script to burn or remove: the engine would destroy the object if this gave nothing.
	/// </summary>
	protected override GameObject CreateRagdoll()
	{
		if ( Actor is { HasRagdoll: true } && base.CreateRagdoll() is { } ragdoll )
			return ragdoll;
		Actor?.LieDead();
		return GameObject;
	}

	/// <summary>How long Sandbox leaves a body lying, in seconds, and its setting that keeps them.</summary>
	const float CorpseLifetime = 30;
	const string KeepCorpses = "sandbox.keepcorpses.npcs";

	/// <summary>Dead already, as a save has it: its body is made without a death that anyone hears of. On the host.</summary>
	internal void MakeCorpse()
	{
		CreateRagdoll();
		// Sandbox's rule for bodies, which it only sets going as an NPC dies: its remover takes them, and they're cleared away
		// after a while, here counted from the load. In a game without the setting nothing clears them away.
		GameObject.Tags.Add( "removable" );
		if ( ConsoleSystem.GetValue( KeepCorpses ) is { } keeps && !keeps.ToBool() )
			(Components.Get<ModelPhysics>( FindMode.EverythingInSelf ) ?? (Component)Actor)?.Invoke( CorpseLifetime, GameObject.Destroy );
		// As the engine does once a death has been heard of.
		foreach ( var layer in GetComponents<BaseNpcLayer>( true ).ToArray() )
			layer.Destroy();
		Destroy();
	}
}
