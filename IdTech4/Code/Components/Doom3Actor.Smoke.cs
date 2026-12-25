using IdTech4.Scripting;
using Sandbox.Diagnostics;

namespace IdTech4;

// The smoke that an actor's joints let go (idAI in base gamex86.dll: SpawnParticles 0x100bc1b0, UpdateParticles 0x100b3f50),
// such as a chainsaw's, and what rises from one that burns away. The host says which there is, each machine lets go its own.
public sealed partial class Doom3Actor
{
	static readonly ProfileScope ScopeSmoke = new( "Doom3Actor.Smoke" );

	/// <summary>A particle system on a joint, and how it's getting on on this machine.</summary>
	sealed class JointSmoke
	{
		public string Particle, Joint;

		/// <summary>The game time it was started at, as this machine last knew.</summary>
		public int Started;

		/// <summary>In <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds; a start of 0 is for one that's done.</summary>
		public int StartMs, PreviousMs;
	}

	/// <summary>Those of its <c>smokeParticleSystem*</c> keys, then those of its <c>smoke_burnParticleSystem*</c>.</summary>
	JointSmoke[] jointSmokes;

	/// <summary>How many of them there are before it burns.</summary>
	int smokesAlive;

	/// <summary>The game times that they were started at, 0 for one that's off. Those of its burning are added as it does.</summary>
	[Sync( SyncFlags.FromHost )] public NetList<int> SmokeTimes { get; set; } = new();

	internal bool Smokes => SmokeTimes.Count > 0;

	JointSmoke[] JointSmokes()
	{
		if ( jointSmokes is not null )
			return jointSmokes;
		var all = new List<JointSmoke>();
		var keys = Doom3EntityEvents.KeysOf( Entity ).ToArray();
		void Add( string prefix )
		{
			foreach ( var key in keys )
			{
				if ( !key.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) || Key( key ) is not { Length: > 0 } value )
					continue;
				// Without a joint after the last dash the one value names both: a chainsaw's "csmoke" is a particle and a joint.
				int dash = value.LastIndexOf( '-' );
				all.Add( dash > 0 ? new() { Particle = value[..dash], Joint = value[(dash + 1)..] } : new() { Particle = value, Joint = value } );
			}
		}
		Add( "smokeParticleSystem" );
		smokesAlive = all.Count;
		Add( "smoke_burnParticleSystem" );
		return jointSmokes = [.. all];
	}

	/// <summary>They all start as it spawns (0x100be068), on the host.</summary>
	void SetUpSmoke()
	{
		JointSmokes();
		for ( int i = 0; i < smokesAlive; i++ )
			SmokeTimes.Add( Math.Max( script.Now, 1 ) );
	}

	/// <summary>Those of its burning start with it (0x100bf4d0).</summary>
	void SmokeAsItBurns()
	{
		for ( int i = SmokeTimes.Count; i < JointSmokes().Length; i++ )
			SmokeTimes.Add( Math.Max( script.Now, 1 ) );
	}

	/// <summary>One of them by its number, or all by a negative one, started anew or stopped (0x100c1aa0).</summary>
	void SetSmokeVisibility( int number, bool on )
	{
		if ( number >= SmokeTimes.Count )
		{
			Log.Warning( $"Doom 3: Particle #{number} out of range ({SmokeTimes.Count} particles) on entity '{Entity.EntityName}'" );
			return;
		}
		for ( int i = Math.Max( number, 0 ); i < (number < 0 ? SmokeTimes.Count : number + 1); i++ )
		{
			int time = on ? Math.Max( script.Now, 1 ) : 0;
			if ( SmokeTimes[i] != time )
				SmokeTimes[i] = time;
		}
	}

	/// <summary>Those on a joint start over, as by an animation's frame: the dust of a foot that comes down (0x100b42d0).</summary>
	void RestartSmoke( string joint )
	{
		var smokes = JointSmokes();
		for ( int i = 0; i < smokes.Length && i < SmokeTimes.Count; i++ )
			if ( smokes[i].Joint.Equals( joint, StringComparison.OrdinalIgnoreCase ) )
				SmokeTimes[i] = Math.Max( script.Now, 1 );
	}

	/// <summary>
	/// Lets go what's due where the joints are drawn, a tic at a time as a weapon's smoke is. A system that's done starts again
	/// for as long as it lives (0x100bc938 clears that as it dies).
	/// </summary>
	internal void LetSmokeGo( int time )
	{
		if ( Application.IsDedicatedServer || !IsShown || Entity.Game is not { } game || Doom3ParticleSystem.Get( Scene ) is not { } system )
			return;
		using var profile = ScopeSmoke.Start();
		var smokes = JointSmokes();
		int now = Doom3ParticleSystem.SmokeNow;
		for ( int i = 0; i < smokes.Length && i < SmokeTimes.Count; i++ )
		{
			var smoke = smokes[i];
			if ( smoke.Started != SmokeTimes[i] )
			{
				smoke.Started = SmokeTimes[i];
				// As long ago as on the host: somebody who joins sees no more of it than the others.
				smoke.StartMs = smoke.Started == 0 ? 0 : now - Math.Max( time - smoke.Started, 0 );
				smoke.PreviousMs = Doom3ParticleSystem.StartSmoke( now );
			}
			if ( smoke.StartMs == 0 )
				continue;
			if ( !TryGetJoint( smoke.Joint, out var joint ) )
			{
				// 0x100b239e
				Log.Warning( $"Doom 3: Unknown particleJoint '{smoke.Joint}' on '{Entity.EntityName}'" );
				smoke.StartMs = 0;
				continue;
			}
			if ( now - smoke.PreviousMs > Doom3ParticleSystem.MaxSmokeCatchUpMs )
				smoke.PreviousMs = now - Formats.ParticleSmoke.TicMs;
			while ( smoke.StartMs != 0 && smoke.PreviousMs + Formats.ParticleSmoke.TicMs <= now )
			{
				int at = smoke.PreviousMs + Formats.ParticleSmoke.TicMs;
				if ( !system.EmitSmoke( game, smoke.Particle, smoke.StartMs, ref smoke.PreviousMs, Random.Shared.Float( -1, 1 ), joint.Position, joint.Rotation, at ) )
					smoke.StartMs = IsDead ? 0 : at;
				smoke.PreviousMs = at;
			}
		}
	}
}
