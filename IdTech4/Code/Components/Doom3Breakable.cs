namespace IdTech4;

/// <summary>
/// A <c>func_damagable</c> (idDamagable, d3xp gamex86.dll 0x10060250 and 0x1005ff40; the entityDef explains its keys): fires
/// its targets each time its health is gone, or it's activated, and shows it by its shader parms and its <c>broken</c>
/// model. The rods that keep phobos2's hunter invulnerable are such things.
/// </summary>
/// <remarks>On the host. <c>hideWhenBroken</c>, which no map has, isn't read.</remarks>
[Title( "Doom 3 Breakable" ), Category( "Doom 3" ), Icon( "broken_image" )]
public sealed class Doom3Breakable : Component, Component.IDamageable, IDoom3Activatable, IDoom3Saved
{
	[Property] public int SpawnHealth { get; set; } = 5;

	/// <summary>How often it can break; below 0, without end.</summary>
	[Property] public int Count { get; set; } = 1;

	/// <summary>Seconds after it breaks in which it takes no damage.</summary>
	[Property] public float Pause { get; set; } = 0.1f;

	/// <summary>Goes through its states in turn.</summary>
	[Property] public bool Cycles { get; set; }

	[Property] public int States { get; set; } = 1;

	/// <summary>The state it's always put in; 0 for a random one of its own.</summary>
	[Property] public float ForcedState { get; set; }

	int health;
	int left;
	bool takesDamage = true;

	/// <summary>In milliseconds of the game clock.</summary>
	int nextBreak;

	Doom3Entity Entity => Components.Get<Doom3Entity>();
	int Now => Doom3ScriptSystem.Get( Scene )?.EventTime ?? 0;

	string IDoom3Saved.StateName => "breakable";

	protected override void OnAwake() => (health, left) = (SpawnHealth, Count);

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		health = SpawnHealth - state.Value( "lost", SpawnHealth - health );
		left = Count - state.Value( "broken", Count - left );
		takesDamage = !state.Value( "off", !takesDamage );
		nextBreak = state.Value( "next", nextBreak );
	}

	public void OnDamage( in DamageInfo info )
	{
		// Nothing hits a hidden one: the game takes it out of the world with its clip model.
		if ( !Doom3EntitySync.IsAuthority || Scene.IsEditor || !takesDamage || info.Tags.Has( "impact" ) || Entity is not { IsHidden: false } )
			return;
		int points = Doom3Damage.Of( info ) is { } def ? def.EntityPoints : (int)MathF.Ceiling( MathF.Max( 0, info.Damage ) );
		// What comes too soon is given back (0x1006025d).
		if ( points == 0 || health - points <= 0 && Now < nextBreak )
			return;
		health -= points;
		if ( health <= 0 )
			Break( info.Attacker );
	}

	public void Activate( GameObject activator )
	{
		if ( Doom3EntitySync.IsAuthority )
			Break( activator );
	}

	void Break( GameObject activator )
	{
		if ( Entity is not { } entity )
			return;
		nextBreak = Now + (int)(Pause * 1000);
		if ( left > 0 )
		{
			left--;
			if ( left == 0 )
				takesDamage = false;
			else
				health = SpawnHealth;
		}
		if ( Doom3EntityEvents.Value( entity, "broken" ) is { Length: > 0 } broken )
			Doom3Spawner.Get( Scene )?.SetModel( entity, broken );
		if ( Doom3ShaderParms.For( entity ) is { } parms )
		{
			float state = parms.Parm( 7 );
			if ( Cycles )
				state = state + 1 > States ? 0 : state + 1;
			else
				state = ForcedState != 0 ? ForcedState : 1 + (States > 0 ? System.Random.Shared.Next( States ) : 0);
			parms.SetParm( 4, Now * -0.001f );
			parms.SetParm( 7, state );
		}
		entity.ActivateTargets( activator );
	}
}
