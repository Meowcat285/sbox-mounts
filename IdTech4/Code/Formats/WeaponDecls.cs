namespace IdTech4.Formats;

/// <summary>
/// What a kind of damage does, from an entityDef such as <c>damage_bullet_pistol</c>.
/// </summary>
public sealed record DamageDescription
{
	public string Name { get; init; }
	public float Damage { get; init; }

	/// <summary>
	/// The <c>damage</c> key as a player's damage reads it: GetInt, atoi of the text with "20" when there's none (idPlayer's
	/// damage points, gamex86.dll 0x10074B83..0x10074B9A).
	/// </summary>
	public int Points { get; init; } = 20;

	/// <summary>How far it reaches when it's splash damage (the game's default is 50).</summary>
	public float Radius { get; init; }

	/// <summary>
	/// Whether the def has a <c>radius</c> key at all, whatever it says: what an exploding barrel takes for splash damage
	/// (idExplodingBarrel::Damage, base gamex86.dll 0x10057710: FindKey("radius")), which sets it off rather than hurting it.
	/// </summary>
	public bool HasRadius { get; init; }

	/// <summary>
	/// The <c>damage</c> key as idEntity::Damage reads it for whatever isn't a player (base gamex86.dll 0x1001ec40): atoi of
	/// the text, 0 without one. The scale it's given isn't applied.
	/// </summary>
	public int EntityPoints { get; init; }

	/// <summary>How hard what's hit is pushed, or 0 if it doesn't say.</summary>
	public float Push { get; init; }

	/// <summary>How hard what's in reach is pushed when it's splash damage: <see cref="Push"/>, else 100 times its damage.</summary>
	public float SplashPush { get; init; }

	/// <summary>How much of it whoever caused splash damage takes themselves (the game's default is 0.5).</summary>
	public float AttackerDamageScale { get; init; } = 0.5f;

	/// <summary>How much whoever caused splash damage is pushed by it (the game's default is 0).</summary>
	public float AttackerPushScale { get; init; }

	/// <summary>
	/// What a player's damage is multiplied by when the player caused it (<c>selfDamageScale</c>; idPlayer's damage points,
	/// gamex86.dll 0x10074C68..0x10074CB6: "1" in single player, "0.5" in multiplayer when the def hasn't got it). The
	/// in-hand grenade's 20 is what kills a player who holds it too long.
	/// </summary>
	public float SelfDamageScale { get; init; } = 1;

	/// <summary>
	/// How hard a player it damages is knocked back (<c>knockback</c>, read as an integer with "20" as its default: idPlayer's
	/// Damage, gamex86.dll 0x10074F7E..0x10074F8A).
	/// </summary>
	public int Knockback { get; init; } = 20;

	/// <summary>
	/// Which way a monster's attack hits, from the way it faces (<c>kickDir</c>, 0 by default: 0x100b359e and 0x100b942c).
	/// </summary>
	public Vector3 KickDirection { get; init; }

	/// <summary>How long (ms) and how hard a player's view is kicked (<c>kick_time</c>, <c>kick_amplitude</c>; see <c>Doom3ViewKick</c>).</summary>
	public float KickTime { get; init; }
	public float KickAmplitude { get; init; }

	/// <summary>Sound shaders by key, such as <c>snd_hit</c>, <c>snd_miss</c> and <c>snd_flesh</c>.</summary>
	public IReadOnlyDictionary<string, string> Sounds { get; init; } = new Dictionary<string, string>();

	/// <summary>The smoke let go where it wounds what it hits, by key (<c>smoke_wound_flesh</c>, ...).</summary>
	public IReadOnlyDictionary<string, string> Wounds { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Something that a weapon launches, from an entityDef such as <c>projectile_rocket</c>.
/// </summary>
public sealed record ProjectileDescription
{
	public string Name { get; init; }

	/// <summary>The path of its model, or null for bullets, which aren't seen.</summary>
	public string Model { get; init; }

	/// <summary>The particle system that's its model instead (an imp's fireball), or null.</summary>
	public string ModelParticle { get; init; }

	/// <summary>
	/// A second model drawn where it is (<c>model_two</c>, the BFG ball's outer arcs): idBFGProjectile::Launch makes it a
	/// render entity of its own (gamex86.dll 0x10090d4b..0x10090e9b). Null if it has none.
	/// </summary>
	public string ModelTwo { get; init; }

	/// <summary>
	/// Whether it may be a tracer (<c>tracers</c>), and the model it then has (<c>model_tracer</c>): idProjectile::Launch
	/// gives it that model for one launch in two (gamex86.dll 0x1008a09a..0x1008a125, see <c>Doom3Projectile</c>).
	/// </summary>
	public bool Tracers { get; init; }
	public string TracerModel { get; init; }

	/// <summary>
	/// <c>random_shader_spin</c>: its model's parm 5 is a random 0 to 0.5 from launch (gamex86.dll 0x1008a4b6..0x1008a4e9),
	/// which the plasma bolt's material turns by (<c>rotate parm5 * time</c>).
	/// </summary>
	public bool RandomShaderSpin { get; init; }

	/// <summary>Its <c>spawnclass</c>, such as <c>idProjectile</c> or <c>idBFGProjectile</c>.</summary>
	public string SpawnClass { get; init; }

	/// <summary>In its own axes: forward, left, up.</summary>
	public Vector3 Velocity { get; init; }
	public Vector3 AngularVelocity { get; init; }

	/// <summary>How fast it falls, in units per second per second.</summary>
	public float Gravity { get; init; }

	/// <summary>How long it lasts, in seconds.</summary>
	public float Fuse { get; init; }

	/// <summary>How much of its speed is left after it bounces. 0 means that it doesn't.</summary>
	public float Bounce { get; init; }

	/// <summary>How much of its speed it loses to the air each second.</summary>
	public float LinearFriction { get; init; }

	/// <summary>Its rigid body's <c>angular_friction</c>, <c>contact_friction</c> and <c>mass</c> (idProjectile::Launch 0x10089c67..0x10089d18).</summary>
	public float AngularFriction { get; init; }
	public float ContactFriction { get; init; }
	public float Mass { get; init; }

	public bool DetonateOnFuse { get; init; }
	public bool DetonateOnWorld { get; init; }
	public bool DetonateOnActor { get; init; }

	/// <summary>Whether it starts at the weapon's barrel, rather than at the eye.</summary>
	public bool LaunchFromBarrel { get; init; }

	/// <summary>
	/// The bounds of its clip model in its own axes, as an entity's default clip model is made from its def (gamex86.dll
	/// 0x10021f80): <c>mins</c>/<c>maxs</c>, else <c>size</c> (x and y centred, z from 0 up, 0x10022137..0x1002217b); empty
	/// (<see cref="HasClip"/> false) when it has neither, where the game would fall back to <c>clipmodel</c> or its model.
	/// </summary>
	public BBox Clip { get; init; }
	public bool HasClip { get; init; }

	/// <summary>The sides of the upright cylinder (<c>cylinder</c>, at least 3) its clip model is within <see cref="Clip"/>; 0 if it isn't one.</summary>
	public int ClipCylinder { get; init; }

	/// <summary>The sides of the cone (<c>cone</c>, at least 3; read only without <c>cylinder</c>) its clip model is within <see cref="Clip"/>; 0 if it isn't one.</summary>
	public int ClipCone { get; init; }

	/// <summary>
	/// The corners of its clip model in its own axes, as the game's trace model puts them (gamex86.dll): a box's 8
	/// (0x10147a80); an n-sided cylinder's two rings (0x10146890) and a cone's apex at (0, 0, maxs z) over one ring at
	/// mins z (0x10146f50), each ring's corner i at the centre plus (half x · cos(2πi/n), half y · sin(2πi/n)). Every player
	/// projectile but the grenade is a 3-sided cone, the grenade a 6-sided cylinder. Null without bounds.
	/// </summary>
	public Vector3[] ClipCorners()
	{
		if ( !HasClip )
			return null;
		var center = Clip.Center;
		var half = Clip.Size * 0.5f;
		Vector3 Ring( int i, int n, float z ) => new( center.x + half.x * MathF.Cos( MathF.PI * 2 * i / n ), center.y + half.y * MathF.Sin( MathF.PI * 2 * i / n ), z );
		if ( ClipCylinder > 0 )
			return Enumerable.Range( 0, ClipCylinder ).SelectMany( i => new[] { Ring( i, ClipCylinder, Clip.Mins.z ), Ring( i, ClipCylinder, Clip.Maxs.z ) } ).ToArray();
		if ( ClipCone > 0 )
			return Enumerable.Range( 0, ClipCone ).Select( i => Ring( i, ClipCone, Clip.Mins.z ) ).Append( new Vector3( 0, 0, Clip.Maxs.z ) ).ToArray();
		return Clip.Corners.ToArray();
	}

	public DamageDescription Damage { get; init; }
	public DamageDescription Splash { get; init; }

	/// <summary>The impulse that it adds to what it hits.</summary>
	public float Push { get; init; }

	public Color LightColor { get; init; }
	public float LightRadius { get; init; }
	public Color ExplodeLightColor { get; init; }
	public float ExplodeLightRadius { get; init; }
	public float ExplodeLightFadeTime { get; init; }

	/// <summary>
	/// The explosion light's material (<c>mtr_explode_light_shader</c>), or null: idProjectile::Explode (gamex86.dll
	/// 0x1008fd03) only makes the light when it's given.
	/// </summary>
	public string ExplodeLightShader { get; init; }

	/// <summary>
	/// The light in flight's material (<c>mtr_light_shader</c>), or null. idProjectile's spawn (gamex86.dll
	/// 0x1008d12e..0x1008d1ec) sets that light's material, radius and colour only when the name isn't empty, so with none
	/// nothing is lit in flight whatever <c>light_radius</c> says: dhewm3's light dumps show no light on the rocket
	/// (<c>light_radius</c> 160, empty shader) over its 5 tics of flight, and the BFG ball's (<c>lights/baronflash</c>).
	/// </summary>
	public string LightShader { get; init; }

	/// <summary><c>light_offset</c>: where the light in flight sits from the origin, in the projectile's physics axes (0x1008a752..0x1008a7f2).</summary>
	public Vector3 LightOffset { get; init; }

	/// <summary>The decal that it leaves where it hits, and how big that is.</summary>
	public string DecalMaterial { get; init; }
	public float DecalSize { get; init; }

	/// <summary>Sound shaders by key, such as <c>snd_fly</c>, <c>snd_explode</c> and <c>snd_metal</c>.</summary>
	public IReadOnlyDictionary<string, string> Sounds { get; init; } = new Dictionary<string, string>();

	/// <summary>
	/// Its particle effects by key: <c>smoke_fly</c> (let go by the smoke system while it flies), and what's drawn where it
	/// detonates: <c>model_detonate</c>, else by what it hit, <c>model_smokespark</c>, <c>model_ricochet</c> or
	/// <c>model_smoke</c> (see <c>Doom3Projectile</c>). Empty values are left out.
	/// </summary>
	public IReadOnlyDictionary<string, string> Effects { get; init; } = new Dictionary<string, string>();

	/// <summary><c>detonation_axis</c>, which its detonation is turned to if given (null if not).</summary>
	public Vector3? DetonationAxis { get; init; }

	/// <summary>Milliseconds it stays after it detonates (<c>remove_time</c>, default 1500).</summary>
	public int RemoveTime { get; init; } = 1500;

	/// <summary>Every key of its entityDef (and those it inherits), for what only one class reads (the soul cube's, the BFG's).</summary>
	public IReadOnlyDictionary<string, string> Args { get; init; } = new Dictionary<string, string>();

	/// <summary>A number from <see cref="Args"/> (idDict::GetFloat: what it starts with), or <paramref name="fallback"/> without it.</summary>
	public float ArgFloat( string key, float fallback ) =>
		Args.TryGetValue( key, out var text ) && Lexer.TryParse( text.Trim().Split( ' ', '\t' )[0], out float value ) ? value : fallback;

	/// <summary>A vector from <see cref="Args"/> (idDict::GetVector: three numbers, missing ones 0), or the default's.</summary>
	public Vector3 ArgVector( string key, string fallback )
	{
		var parts = (Args.TryGetValue( key, out var text ) ? text : fallback).Split( (char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries );
		float At( int i ) => i < parts.Length && Lexer.TryParse( parts[i], out float v ) ? v : 0;
		return new Vector3( At( 0 ), At( 1 ), At( 2 ) );
	}

	/// <summary>Whether it's a bullet: it isn't seen, so where it goes is all there is to it.</summary>
	public bool IsBullet => Model is null && Splash is null;

	/// <summary>How far it flies before its fuse runs out.</summary>
	public float Range => Velocity.Length * Fuse;
}

/// <summary>An idDebris entityDef: thrown-out pieces such as brass (see <see cref="WeaponDecls.ReadDebris"/>).</summary>
public sealed record DebrisDescription
{
	public string Name { get; init; }

	/// <summary>The path of its model, or null.</summary>
	public string Model { get; init; }

	/// <summary>
	/// Its <c>velocity</c>, in its own axes: what it flies with in the tic it's launched, before EjectBrass gives brass a speed of
	/// its own (see <see cref="Doom3BrassSystem.Eject"/>).
	/// </summary>
	public Vector3 Velocity { get; init; }

	/// <summary>Its box (<c>mins</c>/<c>maxs</c>), what it collides with if its model gives none.</summary>
	public Vector3 Mins { get; init; }
	public Vector3 Maxs { get; init; }

	/// <summary>Air friction for moving and turning (per second), and friction where it touches.</summary>
	public float LinearFriction { get; init; }
	public float AngularFriction { get; init; }
	public float ContactFriction { get; init; }

	/// <summary>How much speed it keeps when it bounces.</summary>
	public float Bounce { get; init; }
	public float Mass { get; init; }

	/// <summary>How fast it falls (units/s²), along the world's gravity.</summary>
	public float Gravity { get; init; }

	/// <summary>Seconds until it's removed.</summary>
	public float Fuse { get; init; }

	/// <summary>The sound shader of its first touch (<c>snd_bounce</c>), or null.</summary>
	public string BounceSound { get; init; }

	/// <summary>Smoke it trails while it lives (<c>smoke_fly</c>), or null; no brass has one.</summary>
	public string FlySmoke { get; init; }

	/// <summary><c>random_velocity</c>: each part of its launch speed is scaled by a random 0.5 to 1.5 (idDebris::Launch).</summary>
	public bool RandomVelocity { get; init; }

	/// <summary><c>angular_velocity</c>, degrees a second in its own axes.</summary>
	public Vector3 AngularVelocity { get; init; }

	/// <summary>Its <c>skin</c>, or null.</summary>
	public string Skin { get; init; }
}

/// <summary>
/// A weapon that players can carry, from an entityDef such as <c>weapon_pistol</c>, and the script that it's run by.
/// </summary>
public sealed record WeaponDescription
{
	/// <summary>Its entityDef, such as <c>weapon_pistol</c>.</summary>
	public string Name { get; init; }

	/// <summary>What the game calls it.</summary>
	public string Title { get; init; }

	/// <summary>Its script object, such as <c>weapon_pistol</c>, which is what it does.</summary>
	public string ScriptObject { get; init; }

	/// <summary>Where it is among the player's weapons (<c>def_weaponN</c> of the player's entityDef), or -1.</summary>
	public int Slot { get; init; } = -1;

	/// <summary>The path of the model that lies in the world.</summary>
	public string PickupModel { get; init; }

	/// <summary>The model declarations of what's seen in first and third person.</summary>
	public string ViewModel { get; init; }
	public string WorldModel { get; init; }

	/// <summary>The ammo that it uses, such as <c>ammo_bullets</c>, or null if it uses none.</summary>
	public string AmmoType { get; init; }
	public int AmmoRequired { get; init; }

	/// <summary>Whether a shot's damage power decides how much ammo it takes (<c>powerAmmo</c>, the BFG's).</summary>
	public bool PowerAmmo { get; init; }

	/// <summary>How much it holds before it has to be reloaded, or 0 if it's fed straight from what's carried.</summary>
	public int ClipSize { get; init; }

	/// <summary>How much ammo comes with it.</summary>
	public int StartingAmmo { get; init; }

	public ProjectileDescription Projectile { get; init; }
	public DamageDescription Melee { get; init; }
	public float MeleeDistance { get; init; }

	/// <summary>Whether its melee hits sound like what they hit (<c>impact_damage_effect</c>); if not, they sound like misses.</summary>
	public bool ImpactDamageEffect { get; init; }

	/// <summary>
	/// The smoke let go at the barrel after a shot (<c>smoke_muzzle</c>; GetWeaponDef, gamex86.dll 0x100a3dee), and with
	/// <c>continuousSmoke</c> all the time, started again each time it's done (PresentWeapon 0x100a66ae).
	/// </summary>
	public string SmokeMuzzle { get; init; }
	public bool ContinuousSmoke { get; init; }
	/// <summary>Resurrection of Evil's <c>smoke_joint</c>: the view model joint its muzzle smoke comes from (the grabber's).</summary>
	public string SmokeJoint { get; init; }

	/// <summary>The smoke where a melee attack strikes (<c>smoke_strike</c>, the chainsaw's).</summary>
	public string SmokeStrike { get; init; }

	/// <summary>
	/// The casing a shot throws out (<c>def_ejectBrass</c>, an idDebris def; GetWeaponDef, gamex86.dll 0x100a476a), or null,
	/// and how long after the shot (<c>ejectBrassDelay</c> in milliseconds, 0x100a472f: weapon +0x814).
	/// </summary>
	public DebrisDescription Brass { get; init; }
	public int BrassDelayMs { get; init; }

	/// <summary>How far shots can be off, in degrees.</summary>
	public float Spread { get; init; }

	/// <summary>Whether firing it doesn't give its owner away to monsters (<c>silent_fire</c>).</summary>
	public bool IsSilent { get; init; }

	/// <summary>The light when it fires, or that it is for a flashlight.</summary>
	public Color FlashColor { get; init; }
	public float FlashRadius { get; init; }

	/// <summary>Seconds, or 0 if the game's default is used.</summary>
	public float FlashTime { get; init; }
	public bool FlashIsPointLight { get; init; } = true;

	/// <summary>The light's material (<c>mtr_flashShader</c>: <c>muzzleflash</c>, the BFG's <c>lights/bfg_flare</c>), or null.</summary>
	public string FlashShader { get; init; }

	/// <summary>Where a projected light points and how far it spreads, from where it is.</summary>
	public Vector3 FlashTarget { get; init; }
	public Vector3 FlashUp { get; init; }
	public Vector3 FlashRight { get; init; }

	/// <summary>Sound shaders by key, such as <c>snd_fire</c> and <c>snd_lowammo</c>.</summary>
	public IReadOnlyDictionary<string, string> Sounds { get; init; } = new Dictionary<string, string>();

	/// <summary>Skins by key, such as <c>skin_nade</c>.</summary>
	public IReadOnlyDictionary<string, string> Skins { get; init; } = new Dictionary<string, string>();

	/// <summary>The numbers that its script defines.</summary>
	public ScriptDefines Defines { get; init; }
}

/// <summary>
/// Reads what weapons are, out of what a game declares.
/// </summary>
public static class WeaponDecls
{
	/// <summary>
	/// The script objects of the weapons that are implemented: those of the base game. Each runs its own script on the VM;
	/// the PDA's (<c>item_pda</c>) opens its screen through the owner's <c>openPDA</c> (see <c>Doom3Pda</c>), and the soul
	/// cube's projectile is an idSoulCubeMissile (see <c>Doom3Projectile.SoulCube.cs</c>).
	/// </summary>
	public static readonly HashSet<string> Supported = new( StringComparer.OrdinalIgnoreCase )
	{
		"weapon_fists", "weapon_flashlight", "weapon_chainsaw", "weapon_pistol", "weapon_shotgun", "weapon_machinegun",
		"weapon_chaingun", "weapon_handgrenade", "weapon_plasmagun", "weapon_rocketlauncher", "weapon_bfg", "item_pda",
		"weapon_soulcube",
		// Resurrection of Evil's (d3xp's weapon_scriptobjects): the double-barrel, the artifact with its three powers, and the
		// grabber (props and movables; monsters and projectiles aren't grabbed yet).
		"weapon_shotgun_double", "weapon_bloodstone_passive", "weapon_bloodstone_active1", "weapon_bloodstone_active2",
		"weapon_bloodstone_active3", "weapon_grabber",
	};

	/// <summary>The PDA's entityDef (<c>def_weapon12</c> of the player).</summary>
	public const string Pda = "weapon_pda";

	/// <summary>The weapons that players can carry and that are implemented: items that have a view model and a supported script.</summary>
	public static IEnumerable<EntityDecl> Find( Decls decls ) => decls.Entities.Values.Where( x =>
		// The fists have no class: they're never in the world, only in players' hands.
		decls.ValueOf( x, "spawnclass" ) is "idItem" or null && x.Values.ContainsKey( "model_view" )
		&& Supported.Contains( decls.ValueOf( x, "weapon_scriptobject" ) ?? "" ) );

	static float Number( string text, float fallback = 0 ) => text is not null && Lexer.TryParse( text.Trim(), out float value ) ? value : fallback;

	static Vector3 Vector( string text )
	{
		var parts = (text ?? "").Split( (char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries );
		return parts.Length == 3 ? new Vector3( Number( parts[0] ), Number( parts[1] ), Number( parts[2] ) ) : default;
	}

	static Color ToColor( string text )
	{
		var v = Vector( text );
		return new Color( v.x, v.y, v.z );
	}

	static string NonEmpty( string text ) => string.IsNullOrWhiteSpace( text ) ? null : text.Trim();

	/// <summary>Every value whose key starts with something, from the entity and what it's based on, those nearest winning.</summary>
	internal static Dictionary<string, string> WithPrefix( Decls decls, EntityDecl entity, string prefix )
	{
		var chain = new List<EntityDecl>();
		for ( var next = entity; next is not null && chain.Count < 32 && !chain.Contains( next ); )
		{
			chain.Add( next );
			next = next.Values.TryGetValue( "inherit", out var parent ) ? decls.Entities.GetValueOrDefault( parent.ToLowerInvariant() ) : null;
		}
		var values = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var decl in Enumerable.Reverse( chain ) )
		{
			foreach ( var (key, value) in decl.Values )
			{
				if ( key.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
					values[key] = value;
			}
		}
		foreach ( var key in values.Where( x => string.IsNullOrWhiteSpace( x.Value ) ).Select( x => x.Key ).ToArray() )
			values.Remove( key );
		return values;
	}

	public static DamageDescription ReadDamage( Decls decls, string name )
	{
		if ( NonEmpty( name ) is not { } key || decls.Entities.GetValueOrDefault( key.ToLowerInvariant() ) is not { } entity )
			return null;
		string Value( string k ) => decls.ValueOf( entity, k );
		float damage = Number( Value( "damage" ) );
		return new DamageDescription
		{
			Name = entity.Name,
			Damage = damage,
			Points = (int)Math.Truncate( Number( Value( "damage" ), 20 ) ),
			// The defaults are those of the game's splash damage (gamex86.dll).
			Radius = Number( Value( "radius" ), 50 ),
			HasRadius = Value( "radius" ) is not null,
			EntityPoints = (int)Math.Truncate( Number( Value( "damage" ), 0 ) ),
			Push = Number( Value( "push" ) ),
			SplashPush = Number( Value( "push" ), damage * 100 ),
			AttackerDamageScale = Number( Value( "attackerDamageScale" ), 0.5f ),
			AttackerPushScale = Number( Value( "attackerPushScale" ) ),
			// The single-player default (U7: the mount plays the campaign's rules in multiplayer too)
			SelfDamageScale = Number( Value( "selfDamageScale" ), 1 ),
			// GetInt: atoi of the text, so "0.5" is 0
			Knockback = (int)Math.Truncate( Number( Value( "knockback" ), 20 ) ),
			KickDirection = Vector( Value( "kickDir" ) ),
			KickTime = Number( Value( "kick_time" ) ),
			KickAmplitude = Number( Value( "kick_amplitude" ) ),
			Sounds = WithPrefix( decls, entity, "snd_" ),
			Wounds = WithPrefix( decls, entity, "smoke_wound_" ),
		};
	}

	public static ProjectileDescription ReadProjectile( Decls decls, string name )
	{
		if ( NonEmpty( name ) is not { } key || decls.Entities.GetValueOrDefault( key.ToLowerInvariant() ) is not { } entity )
			return null;
		string Value( string k ) => decls.ValueOf( entity, k );
		// The entity's default clip model (gamex86.dll 0x10021f80), which idProjectile's Spawn copies into its rigid body
		// (0x1008928d..0x100892de): mins and maxs, else size (x and y centred on the origin, z from 0 up), within which an
		// upright cylinder of "cylinder" sides (at least 3; 0x10022189..0x1002220d), else a cone of "cone" sides
		// (0x1002221e..0x1002224a), else a box (0x10022251)
		bool hasClip = false;
		Vector3 mins = default, maxs = default;
		if ( NonEmpty( Value( "mins" ) ) is { } minsText && NonEmpty( Value( "maxs" ) ) is { } maxsText )
		{
			mins = Vector( minsText );
			maxs = Vector( maxsText );
			hasClip = true;
		}
		else if ( NonEmpty( Value( "size" ) ) is { } sizeText )
		{
			var size = Vector( sizeText );
			mins = new Vector3( -size.x * 0.5f, -size.y * 0.5f, 0 );
			maxs = new Vector3( size.x * 0.5f, size.y * 0.5f, size.z );
			hasClip = true;
		}
		hasClip = hasClip && maxs.x > mins.x && maxs.y > mins.y && maxs.z > mins.z;
		int cylinder = (int)Number( Value( "cylinder" ) );
		int cone = cylinder > 0 ? 0 : (int)Number( Value( "cone" ) );
		// Particle systems aren't models that can be loaded.
		static string Loadable( string model ) =>
			model is not null && (model.EndsWith( ".lwo", StringComparison.OrdinalIgnoreCase ) || model.EndsWith( ".ase", StringComparison.OrdinalIgnoreCase )) ? GameFiles.Normalize( model ) : null;
		return new ProjectileDescription
		{
			Name = entity.Name,
			Model = Loadable( NonEmpty( Value( "model" ) ) ),
			ModelParticle = NonEmpty( Value( "model" ) )?.Trim() is { } particle && particle.EndsWith( ".prt", StringComparison.OrdinalIgnoreCase ) ? particle : null,
			ModelTwo = Loadable( NonEmpty( Value( "model_two" ) ) ),
			Tracers = Number( Value( "tracers" ) ) != 0,
			TracerModel = Loadable( NonEmpty( Value( "model_tracer" ) ) ),
			RandomShaderSpin = Number( Value( "random_shader_spin" ) ) != 0,
			SpawnClass = NonEmpty( Value( "spawnclass" ) ),
			Velocity = Vector( Value( "velocity" ) ),
			AngularVelocity = Vector( Value( "angular_velocity" ) ),
			Gravity = Number( Value( "gravity" ) ),
			Fuse = Number( Value( "fuse" ) ),
			Bounce = Number( Value( "bounce" ) ),
			LinearFriction = Number( Value( "linear_friction" ) ),
			AngularFriction = Number( Value( "angular_friction" ) ),
			ContactFriction = Number( Value( "contact_friction" ) ),
			Mass = Number( Value( "mass" ) ),
			DetonateOnFuse = Number( Value( "detonate_on_fuse" ) ) != 0,
			DetonateOnWorld = Number( Value( "detonate_on_world" ) ) != 0,
			DetonateOnActor = Number( Value( "detonate_on_actor" ) ) != 0,
			LaunchFromBarrel = Number( Value( "launchFromBarrel" ) ) != 0,
			Clip = new BBox( mins, maxs ),
			HasClip = hasClip,
			ClipCylinder = cylinder > 0 ? Math.Max( cylinder, 3 ) : 0,
			ClipCone = cone > 0 ? Math.Max( cone, 3 ) : 0,
			Damage = ReadDamage( decls, Value( "def_damage" ) ),
			Splash = ReadDamage( decls, Value( "def_splash_damage" ) ),
			Push = Number( Value( "push" ) ),
			LightColor = ToColor( Value( "light_color" ) ),
			LightRadius = Number( Value( "light_radius" ) ),
			ExplodeLightColor = ToColor( Value( "explode_light_color" ) ),
			ExplodeLightRadius = Number( Value( "explode_light_radius" ) ),
			ExplodeLightFadeTime = Number( Value( "explode_light_fadetime" ) ),
			ExplodeLightShader = Value( "mtr_explode_light_shader" ) is { Length: > 0 } explodeShader ? explodeShader.Trim() : null,
			LightShader = NonEmpty( Value( "mtr_light_shader" ) )?.Trim() is { Length: > 0 } lightShader ? lightShader : null,
			LightOffset = NonEmpty( Value( "light_offset" ) ) is { } lightOffset ? Vector( lightOffset ) : Vector3.Zero,
			DecalMaterial = NonEmpty( Value( "mtr_detonate" ) ),
			DecalSize = Number( Value( "decal_size" ) ),
			Sounds = WithPrefix( decls, entity, "snd_" ),
			Effects = WithPrefix( decls, entity, "smoke_" ).Concat( WithPrefix( decls, entity, "model_" ) ).ToDictionary( x => x.Key.ToLowerInvariant(), x => x.Value.Trim() ),
			DetonationAxis = NonEmpty( Value( "detonation_axis" ) ) is { } axis ? Vector( axis ) : null,
			RemoveTime = (int)Number( Value( "remove_time" ), 1500 ),
			Args = decls.KeysOf( entity ).Where( x => !x.Equals( "inherit", StringComparison.OrdinalIgnoreCase ) )
				.Distinct( StringComparer.OrdinalIgnoreCase ).ToDictionary( x => x, Value, StringComparer.OrdinalIgnoreCase ),
		};
	}

	/// <summary>
	/// An idDebris entityDef (brass), with what idDebris::Launch (gamex86.dll 0x1008ee40) reads of it. EjectBrass (0x100a3140)
	/// sets the speed and spin again right after the launch, but the launch tic's move is still made with <c>velocity</c>
	/// (see <see cref="DebrisDescription.Velocity"/>); <c>angular_velocity</c> isn't kept.
	/// </summary>
	public static DebrisDescription ReadDebris( Decls decls, string name )
	{
		if ( NonEmpty( name ) is not { } key || decls.Entities.GetValueOrDefault( key.ToLowerInvariant() ) is not { } entity )
			return null;
		string Value( string k ) => decls.ValueOf( entity, k );
		var model = NonEmpty( Value( "model" ) );
		return new DebrisDescription
		{
			Name = entity.Name,
			Model = model is not null && (model.EndsWith( ".lwo", StringComparison.OrdinalIgnoreCase ) || model.EndsWith( ".ase", StringComparison.OrdinalIgnoreCase )) ? GameFiles.Normalize( model ) : null,
			Mins = Vector( Value( "mins" ) ),
			Maxs = Vector( Value( "maxs" ) ),
			Velocity = Vector( Value( "velocity" ) ),
			LinearFriction = Number( Value( "linear_friction" ) ),
			AngularFriction = Number( Value( "angular_friction" ) ),
			ContactFriction = Number( Value( "contact_friction" ) ),
			Bounce = Number( Value( "bounce" ) ),
			Mass = Number( Value( "mass" ) ),
			Gravity = Number( Value( "gravity" ) ),
			Fuse = Number( Value( "fuse" ) ),
			BounceSound = NonEmpty( Value( "snd_bounce" ) ),
			FlySmoke = NonEmpty( Value( "smoke_fly" ) ),
			// GetBool: atoi != 0 (0x1008efcf..0x1008f001)
			RandomVelocity = (int)Math.Truncate( Number( Value( "random_velocity" ) ) ) != 0,
			AngularVelocity = Vector( Value( "angular_velocity" ) ),
			Skin = NonEmpty( Value( "skin" ) ) is { } skin ? DeclName.Normalize( skin ) : null,
		};
	}

	/// <summary>Where weapons are among a player's, by their entityDefs: the <c>def_weaponN</c> keys of <c>player_doommarine</c>.</summary>
	public static Dictionary<string, int> ReadSlots( Decls decls )
	{
		var slots = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		if ( decls.Entities.GetValueOrDefault( "player_doommarine" ) is not { } player )
			return slots;
		foreach ( var (key, value) in WithPrefix( decls, player, "def_weapon" ) )
		{
			if ( int.TryParse( key["def_weapon".Length..], out int slot ) )
				slots.TryAdd( value.Trim(), slot );
		}
		return slots;
	}

	/// <summary>How much of each kind of ammo players can carry: the <c>max_ammo_</c> keys of <c>player_doommarine</c>.</summary>
	public static Dictionary<string, int> ReadAmmoLimits( Decls decls )
	{
		var limits = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		if ( decls.Entities.GetValueOrDefault( "player_doommarine" ) is not { } player )
			return limits;
		foreach ( var (key, value) in WithPrefix( decls, player, "max_ammo_" ) )
			limits[$"ammo_{key["max_ammo_".Length..]}"] = (int)Number( value );
		return limits;
	}

	/// <param name="readScript">The text of a script by its path, or null if there's no such file.</param>
	public static WeaponDescription Read( Decls decls, EntityDecl entity, IReadOnlyDictionary<string, int> slots, Func<string, string> readScript )
	{
		string Value( string k ) => decls.ValueOf( entity, k );
		var script = NonEmpty( Value( "weapon_scriptobject" ) );
		var ammo = NonEmpty( Value( "ammoType" ) );
		var scripts = new[] { "script/doom_defs.script", $"script/{script}.script" }.Select( readScript ).Where( x => x is not null );
		bool isPointLight = Number( Value( "flashPointLight" ), 1 ) != 0;
		return new WeaponDescription
		{
			Name = entity.Name,
			Title = NonEmpty( Value( "inv_name" ) ) ?? entity.Name,
			ScriptObject = script,
			Slot = slots.GetValueOrDefault( entity.Name, -1 ),
			// "_DEFAULT" (Resurrection of Evil's artifact) is the engine's placeholder model, not a file.
			PickupModel = NonEmpty( Value( "model" ) ) is { } model && !model.Trim().Equals( "_default", StringComparison.OrdinalIgnoreCase ) ? GameFiles.Normalize( model ) : null,
			ViewModel = NonEmpty( Value( "model_view" ) )?.ToLowerInvariant(),
			WorldModel = NonEmpty( Value( "model_world" ) )?.ToLowerInvariant(),
			AmmoType = ammo,
			AmmoRequired = (int)Number( Value( "ammoRequired" ) ),
			PowerAmmo = Number( Value( "powerAmmo" ) ) != 0,
			ClipSize = (int)Number( Value( "clipSize" ) ),
			StartingAmmo = ammo is null ? 0 : (int)Number( Value( $"inv_{ammo}" ) ),
			Projectile = ReadProjectile( decls, Value( "def_projectile" ) ),
			Melee = ReadDamage( decls, Value( "def_melee" ) ),
			MeleeDistance = Number( Value( "melee_distance" ) ),
			ImpactDamageEffect = Number( Value( "impact_damage_effect" ) ) != 0,
			SmokeMuzzle = NonEmpty( Value( "smoke_muzzle" ) ),
			ContinuousSmoke = Number( Value( "continuousSmoke" ) ) != 0,
			SmokeJoint = NonEmpty( Value( "smoke_joint" ) ),
			SmokeStrike = NonEmpty( Value( "smoke_strike" ) ),
			Brass = ReadDebris( decls, Value( "def_ejectBrass" ) ),
			BrassDelayMs = (int)Number( Value( "ejectBrassDelay" ) ),
			Spread = Number( Value( "spread" ) ),
			IsSilent = Number( Value( "silent_fire" ) ) != 0,
			FlashColor = ToColor( Value( "flashColor" ) ),
			FlashRadius = Number( Value( "flashRadius" ) ),
			FlashTime = Number( Value( "flashTime" ) ),
			FlashIsPointLight = isPointLight,
			FlashShader = NonEmpty( Value( "mtr_flashShader" ) ),
			FlashTarget = Vector( Value( "flashTarget" ) ),
			FlashUp = Vector( Value( "flashUp" ) ),
			FlashRight = Vector( Value( "flashRight" ) ),
			Sounds = WithPrefix( decls, entity, "snd_" ),
			Skins = WithPrefix( decls, entity, "skin_" ),
			Defines = new ScriptDefines( scripts ),
		};
	}
}
