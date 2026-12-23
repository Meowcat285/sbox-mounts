using IdTech4.Formats;
using Sandbox.Npcs;

namespace IdTech4;

/// <summary>
/// The BFG ball's beams (idBFGProjectile, base gamex86.dll): to every actor near it when it's launched, damaging the first
/// of them every 333 ms while it flies, and all of them when it explodes.
/// </summary>
/// <remarks>
/// <para>Launch (0x10090C10): the entities touching the box of <c>damageRadius</c> (default 512, the BFG's 2048) every way,
/// up to 4096; of those, each that isn't the ball or its owner, isn't hidden, takes damage, is alive, is an actor and can be
/// damaged from the ball (CanDamage) gets a beam: a <c>_beam</c> model from the ball to it, parms 0 to 3 at 1, parm 5 a random
/// −0.75..0.75, parm 11 its width <c>beam_WidthFly</c> (24), drawn with <c>skin_beam</c> (skins/duffybolt:
/// <c>textures/particles/duffybolt</c>). <c>snd_beam</c> on the body2 channel whenever anything touched the box (the ball's
/// owner always does: dhewm3 plays player_bfg_arc at every launch). The first damage is due 333 ms on.</para>
/// <para>Think (0x1008C2D0): each beam runs from the ball to the middle of its target's bounds. When the damage is due, the
/// first beam with a target still there gets <c>def_damageFreq</c> (damage_bfgFreq, 5) times the ball's damage power if it can
/// be damaged from the ball, and the next damage is due 333 ms on, inside the loop over the beams, so only the first target
/// is ever damaged so: dhewm3 with two zombies in reach damaged the first 5 every 20-21 tics until it died and went on
/// with its corpse, and never the second.</para>
/// <para>Explode (0x100906C0): each beam whose target can be damaged from the ball is widened to <c>beam_WidthExplode</c>
/// (128) and, unless its target is a player (an entity number below the clients', 0x10090902), takes the ball's
/// <c>def_damage</c> times its damage power (the owner's power-up modifier, 1 here). The beams are removed 750 ms later
/// (EV_RemoveBeams posted at 750 ms for a hit, 0 for a fizzle).</para>
/// <para>The _beam model (Doom3.exe 0x498BF0): a quad from the ball's origin O to the beam's end E, turned to the view: with V
/// the view's origin, m = normalize( (E − O) × ((E − O) / 2 − (V − O)) ) · width / 2, corners O + m, O − m, E + m, E − m with
/// texture coordinates (0, 0), (0, 1), (1, 0), (1, 1). Its vertex colours are parms 0 to 3, which duffybolt doesn't use, so a
/// beam whose target can't be damaged still shows.</para>
/// <para>Actors are NPCs, Doom 3's monsters among them, and players (<see cref="IsBeamTarget"/>).
/// The host picks the targets and they're synced; each machine draws the beams itself, with its own random parm 5.</para>
/// </remarks>
public sealed partial class Doom3Projectile
{
	/// <summary>What the BFG ball's beams reach, chosen by the host at launch.</summary>
	[Sync( SyncFlags.FromHost )] public NetList<GameObject> BeamTargets { get; set; } = new();

	internal static bool IsBfg( ProjectileDescription description ) => description?.SpawnClass == "idBFGProjectile";

	double nextBeamDamage;
	Doom3BeamDraw beamDraw;
	float beamWidth;
	double beamsEndAt = double.MaxValue;

	/// <summary>
	/// <c>snd_beam</c> (player_bfg_arc, looping) on body2. dhewm3 stops it at the explosion: body2 stopped on the tic the
	/// ball explodes, before its explode sound on body. It isn't left for the beams' 750 ms.
	/// </summary>
	SoundHandle arc;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeBeams = new( "Doom3Projectile.Beams" );

	/// <summary>The host's part of the launch: its targets, and when it first damages.</summary>
	void LaunchBeams( ProjectileDescription description )
	{
		float radius = description.ArgFloat( "damageRadius", 512 );
		var box = BBox.FromPositionAndSize( WorldPosition, radius * 2 );
		var owner = Attacker;
		foreach ( var target in ActorsTouching( Scene, box ) )
		{
			if ( BeamTargets.Count >= 4096 || owner.IsValid() && (target == owner || target.IsDescendant( owner ) || owner.IsDescendant( target )) )
				continue;
			if ( !IsBeamTarget( target ) || !CanDamage( Scene, WorldPosition, target ) )
				continue;
			BeamTargets.Add( target );
		}
		nextBeamDamage = Time.NowDouble + 0.333;
	}

	/// <summary>Actors whose bounds touch the box: NPCs and players.</summary>
	static IEnumerable<GameObject> ActorsTouching( Scene scene, BBox box )
	{
		foreach ( var npc in scene.GetAllComponents<BaseNpc>() )
			if ( (npc.Components.Get<Doom3Actor>()?.Bounds ?? npc.GameObject.GetBounds()).Overlaps( box ) ) yield return npc.GameObject;
		foreach ( var player in scene.GetAllComponents<PlayerController>() )
			if ( player.GameObject.GetBounds().Overlaps( box ) ) yield return player.GameObject;
	}

	/// <summary>Not hidden, takes damage and is alive.</summary>
	static bool IsBeamTarget( GameObject go ) =>
		go.IsValid() && go.Active && go.Components.Get<Doom3Entity>() is not { IsHidden: true } && go.Components.Get<Doom3Actor>() is not { TakesDamage: false } && go.Components.Get<Component.IDamageable>( FindMode.EverythingInSelfAndDescendants ) is { Health: > 0 };

	/// <summary>
	/// idEntity::CanDamage from a point: here, as the mount's splash damage decides it, a clear line to the middle of its
	/// bounds through the world (not through characters).
	/// </summary>
	static bool CanDamage( Scene scene, Vector3 origin, GameObject target )
	{
		var center = target.GetBounds().Center;
		var sight = scene.Trace.Ray( origin, center ).WithoutTags( sightPasses ).IgnoreGameObjectHierarchy( target ).Run();
		return !sight.Hit || sight.Fraction >= 0.99f;
	}

	/// <summary>Think's damage, on the host each fixed update while it flies (see the remarks).</summary>
	void DamageBeams( ProjectileDescription description )
	{
		if ( BeamTargets.Count == 0 || Time.NowDouble <= nextBeamDamage )
			return;
		var freq = Game is { } game && description.Args.GetValueOrDefault( "def_damageFreq" ) is { Length: > 0 } name ? WeaponDecls.ReadDamage( game.Decls, name ) : null;
		foreach ( var target in BeamTargets )
		{
			if ( !target.IsValid() )
				continue;
			if ( freq is not null && CanDamage( Scene, WorldPosition, target ) )
				DamageTarget( target, freq, DamagePower != 0 ? DamagePower : 1, freq.Push );
			nextBeamDamage = Time.NowDouble + 0.333;
			break;
		}
	}

	/// <summary>One target's damage; the scale is the one the game passes (the ball's power), with berserk's added here.</summary>
	void DamageTarget( GameObject target, DamageDescription damage, float scale, float push )
	{
		if ( target.Components.Get<Component.IDamageable>( FindMode.EverythingInSelfAndDescendants ) is not { } damageable )
			return;
		// A player takes the game's whole amount at the skill (Doom3Vitals); nothing if that's none.
		float amount = Doom3Vitals.Amount( target, damage, scale * BerserkScale( target ), false, IsAttacker( target, Attacker ) );
		var center = target.GetBounds().Center;
		var direction = (target.WorldPosition - WorldPosition).Normal;
		// The game's Damage knocks a player back from the ball to the player's origin, the feet (dhewm3 doom3-mp-run: a beam
		// tick's knockback dir equals the feet minus the ball's position, 20 = the default knockback, 100 u/s)
		var player = target.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants );
		if ( player.IsValid() )
			Knockback( player, target.WorldPosition - WorldPosition, damage, IsAttacker( target, Attacker ) );
		if ( amount <= 0 && player.IsValid() )
			return;
		var info = new DamageInfo( amount, Attacker, Weapon )
		{
			Origin = WorldPosition,
			Position = center,
			Normal = -direction,
			Impulse = direction * push * DirectPushScale,
		};
		info.Tags.Add( "projectile" );
		damageable.OnDamage( info );
	}

	/// <summary>Explode's part, on the host before the ball's own damage (see the remarks).</summary>
	void ExplodeBeams( ProjectileDescription description )
	{
		foreach ( var target in BeamTargets )
		{
			if ( !target.IsValid() || !Attacker.IsValid() || !CanDamage( Scene, WorldPosition, target ) || description.Damage is not { } damage )
				continue;
			if ( target.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ) is not null )
				continue;
			DamageTarget( target, damage, DamagePower != 0 ? DamagePower : 1, damage.Push );
		}
	}

	/// <summary>Every machine: the beams' draw, made when the ball arrives.</summary>
	void StartBeams( ProjectileDescription description )
	{
		if ( Application.IsDedicatedServer || Game is not { } mount )
			return;
		beamWidth = description.ArgFloat( "beam_WidthFly", 0 );
		var skin = description.Args.GetValueOrDefault( "skin_beam" );
		var materialName = skin is not null && mount.Decls.Skins.GetValueOrDefault( DeclName.Normalize( skin ) ) is { } decl ? decl.Materials.GetValueOrDefault( "_default" ) : null;
		if ( materialName is null || mount.Decls.FindDeclaredMaterial( materialName ) is not { } declared )
			return;
		beamDraw = new Doom3BeamDraw( Scene.SceneWorld, mount, declared );
		if ( mount.FindSound( description.Sounds.GetValueOrDefault( "snd_beam" ) ) is { } sound )
			arc = GameObject.PlaySound( sound );
	}

	void StopArc()
	{
		if ( arc.IsValid() )
			arc.Stop();
		arc = null;
	}

	/// <summary>Every frame on every machine: the beams from where the ball is drawn to their targets.</summary>
	void UpdateBeams( Vector3 origin )
	{
		if ( beamDraw is null )
			return;
		using var _ = ScopeBeams.Start();
		if ( Time.NowDouble >= beamsEndAt )
		{
			beamDraw.Clear();
			return;
		}
		beamDraw.Set( origin, BeamTargets, beamWidth );
	}

	/// <summary>At the explosion, everywhere: wider, and gone 750 ms on.</summary>
	void BeamsExploded( ProjectileDescription description, Vector3 position )
	{
		StopArc();
		if ( beamDraw is null )
			return;
		beamWidth = description.ArgFloat( "beam_WidthExplode", 0 );
		beamsEndAt = Time.NowDouble + 0.75;
		beamDraw.Set( position, BeamTargets, beamWidth );
	}

	void StopBeams()
	{
		StopArc();
		beamDraw?.Remove();
		beamDraw = null;
	}
}

/// <summary>The BFG ball's beams on one machine: the game's <c>_beam</c> quads, each with a live material of its own (its parm 5).</summary>
internal sealed class Doom3BeamDraw : SceneCustomObject
{
	readonly IdTech4Mount mount;
	readonly MaterialDecl declared;
	readonly List<(GameObject Target, LiveMaterial Material)> beams = [];
	readonly List<Vector3> ends = [];
	readonly List<Vertex> vertices = new( 6 );
	Vector3 origin;
	float width;

	/// <summary>Parms an idBeam's spawn keys set (the grabber's <c>_color</c> and parm 6); the BFG's beams have none.</summary>
	readonly IReadOnlyList<(int Parm, float Value)> spawnParms;
	readonly bool randomParm5;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeRender = new( "Doom3BeamDraw.Render" );

	public Doom3BeamDraw( SceneWorld world, IdTech4Mount mount, MaterialDecl declared, IReadOnlyList<(int Parm, float Value)> spawnParms = null ) : base( world )
	{
		this.mount = mount;
		this.declared = declared;
		this.spawnParms = spawnParms;
		randomParm5 = spawnParms is null;
		Flags.IsTranslucent = true;
		Flags.IsOpaque = false;
		Flags.CastShadows = false;
		RenderingEnabled = false;
	}

	/// <summary>The beams now: from <paramref name="from"/> to the middle of each target's bounds, so wide.</summary>
	public void Set( Vector3 from, IEnumerable<GameObject> targets, float beamWidth )
	{
		origin = from;
		width = beamWidth;
		ends.Clear();
		int i = 0;
		var box = new BBox( from, from );
		foreach ( var target in targets )
		{
			if ( i >= beams.Count )
			{
				// A new render entity's parms, parm 5 a random −0.75..0.75 and parm 11 the width (0x10090fa0..)
				var parms = new float[Expression.ParmCount];
				for ( int p = 0; p < parms.Length; p++ )
					parms[p] = Expression.DefaultParm( p );
				if ( randomParm5 )
					parms[5] = System.Random.Shared.Float( -1, 1 ) * 0.75f;
				foreach ( var (parm, value) in spawnParms ?? [] )
					if ( parm < parms.Length )
						parms[parm] = value;
				if ( parms.Length > 11 )
					parms[11] = beamWidth;
				beams.Add( (target, TakeMaterial( parms )) );
			}
			var end = target.IsValid() ? target.GetBounds().Center : from;
			ends.Add( end );
			box = box.AddPoint( end );
			i++;
		}
		Bounds = box.Grow( beamWidth );
		RenderingEnabled = ends.Count > 0;
	}

	public void Clear() => RenderingEnabled = false;

	public override void RenderSceneObject()
	{
		using var _ = ScopeRender.Start();
		var eye = Graphics.CameraPosition;
		var normal = -Graphics.CameraRotation.Forward;
		var tangent = new Vector4( Graphics.CameraRotation.Left, 1 );
		for ( int i = 0; i < ends.Count && i < beams.Count; i++ )
		{
			if ( beams[i].Material?.Material is not { } material )
				continue;
			var d = ends[i] - origin;
			var cross = Vector3.Cross( d, d * 0.5f - (eye - origin) );
			if ( cross.Length < 1e-5f )
				continue;
			var m = cross.Normal * (width != 0 ? width * 0.5f : 1);
			Vertex V( Vector3 p, float s, float t ) => new( p ) { Normal = normal, Tangent = tangent, TexCoord0 = new Vector4( s, t, 0, 0 ), Color = Color.White };
			var v0 = V( origin + m, 0, 0 );
			var v1 = V( origin - m, 0, 1 );
			var v2 = V( ends[i] + m, 1, 0 );
			var v3 = V( ends[i] - m, 1, 1 );
			vertices.Clear();
			vertices.Add( v0 ); vertices.Add( v1 ); vertices.Add( v2 );
			vertices.Add( v2 ); vertices.Add( v1 ); vertices.Add( v3 );
			Graphics.Draw( vertices, vertices.Count, material );
		}
	}

	public void Remove()
	{
		// Kept for the next ball's beams: making a live material and drawing with it the first time cost 9 and 19 ms in a
		// frame (profiler, three beams), handing one new parms costs next to nothing
		foreach ( var beam in beams )
			if ( beam.Material is not null )
				Pool( mount, declared ).Push( beam.Material );
		beams.Clear();
		base.Delete();
	}

	/// <summary>Beam materials no ball uses now, per mount and material, at most <see cref="PoolSize"/> each.</summary>
	static readonly Dictionary<(IdTech4Mount, MaterialDecl), Stack<LiveMaterial>> pools = [];
	const int PoolSize = 16;

	/// <summary>A mount's beam materials go, as it's shut down.</summary>
	internal static void Forget( IdTech4Mount mount )
	{
		foreach ( var key in pools.Keys.Where( x => x.Item1 == mount ).ToArray() )
			pools.Remove( key );
	}

	static Stack<LiveMaterial> Pool( IdTech4Mount mount, MaterialDecl declared )
	{
		if ( !pools.TryGetValue( (mount, declared), out var pool ) )
			pools[(mount, declared)] = pool = new Stack<LiveMaterial>();
		while ( pool.Count > PoolSize )
			pool.Pop().Release();
		return pool;
	}

	LiveMaterial TakeMaterial( float[] parms )
	{
		var pool = Pool( mount, declared );
		while ( pool.Count > 0 )
		{
			var live = pool.Pop();
			if ( live.Material is null )
				continue;
			live.Update( mount, declared, parms, 0 );
			return live;
		}
		return LiveMaterial.Build( mount, declared, parms, 0 );
	}
}
