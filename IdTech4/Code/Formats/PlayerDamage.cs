namespace IdTech4.Formats;

/// <summary>
/// How much health a damageDef takes from a player, as the game works it out (gamex86.dll, base and d3xp the same).
/// Every step is an integer, truncated as the game's ftol does, from products rounded to single precision: dhewm3 (whose
/// float arithmetic is single precision) gave armor 3 for ceil( 15 × 0.2 ), where a double product (3.0000000447) gives 4.
/// Whether Doom3.exe runs the x87 at single precision too (which would give the same) isn't checked.
/// <para>
/// idPlayer::CalcDamagePoints (base 0x10074b80, d3xp 0x10081e50): the def's <c>damage</c> (<see cref="DamageDescription.Points"/>)
/// × the location's <c>damage_scale</c> (the player's only one is head 1); then, in single player and unless the inflictor
/// is the world, × the skill's scale (<see cref="SkillScales"/>, Recruit at least 1); then × the damage scale the caller
/// passes (splash falloff, the projectile's power); then, when the player caused it, × <c>selfDamageScale</c> ("1" in single
/// player); god mode makes it 0; then armor (not used here: the user chose Sandbox's armour, see <see cref="ArmorSave"/>).
/// </para>
/// <para>
/// idPlayer::Damage (base 0x10074e50): with health to lose, in single player × <c>g_damageScale</c> (see
/// <see cref="Final"/>), and at least 1.
/// </para>
/// </summary>
public static class PlayerDamage
{
	/// <summary>
	/// Recruit, Marine, Veteran, Nightmare (base 0x10074bfb..0x10074c53: 0.8 with at least 1, none, 1.7, 3.5). The game's
	/// constants are single precision.
	/// </summary>
	public static readonly float[] SkillScales = [0.8f, 1f, 1.7f, 3.5f];

	/// <summary>
	/// CalcDamagePoints without armor or god mode: the health a hit is worth before <c>g_damageScale</c>.
	/// </summary>
	/// <param name="points">The def's <c>damage</c>.</param>
	/// <param name="skill">0 to 3.</param>
	/// <param name="fromWorld">Whether the inflictor is the world (the game's inflictor is the world for trigger_hurt and
	/// anything that passes none): then skill doesn't count.</param>
	/// <param name="scale">The damage scale the caller passes.</param>
	/// <param name="self">Whether the player caused it.</param>
	/// <param name="selfScale">The def's <c>selfDamageScale</c>.</param>
	public static int Points( int points, int skill, bool fromWorld, float scale, bool self, float selfScale )
	{
		int damage = points;
		if ( !fromWorld )
		{
			switch ( skill )
			{
				case 0:
					damage = Truncate( damage * SkillScales[0] );
					if ( damage < 1 )
						damage = 1;
					break;
				case 2:
					damage = Truncate( damage * SkillScales[2] );
					break;
				case 3:
					damage = Truncate( damage * SkillScales[3] );
					break;
			}
		}
		damage = Truncate( damage * scale );
		// atof of the def's text times the int (0x10074ca5..0x10074cb1)
		if ( self )
			damage = Truncate( selfScale * damage );
		return damage;
	}

	/// <summary>
	/// idPlayer::Damage after armor: nothing if there's nothing to take (0x10075343), else × <paramref name="damageScale"/>
	/// when it's above 0 (0x100753bb..0x100753d9, single player only) and at least 1 (0x100753db).
	/// </summary>
	public static int Final( int damage, float damageScale )
	{
		if ( damage <= 0 )
			return 0;
		if ( damageScale > 0 )
			damage = Truncate( damage * damageScale );
		return Math.Max( damage, 1 );
	}

	/// <summary>
	/// For the record only (the user chose Sandbox's rule on 2026-12-20, so nothing calls this): the armor the game takes
	/// instead of health, CalcDamagePoints 0x10074d0c..0x10074da2. Unless the def has <c>noArmor</c>: ceil( damage ×
	/// protection ) held to the armor there is; with no damage nothing; if that's all the damage, the player keeps 1 of it
	/// as health damage and the armor takes the rest. Protection is <c>g_armorProtection</c> (default 0.3; set to 0.2 at skill
	/// 2 and 3 when the player spawns, 0x10086fd8..0x10087000; multiplayer's is <c>g_armorProtectionMP</c>, 0.6).
	/// Gives (health damage, armor taken).
	/// </summary>
	public static (int Damage, int Armor) ArmorSave( int damage, int armor, float protection )
	{
		int save = Truncate( MathF.Ceiling( damage * protection ) );
		if ( save >= armor )
			save = armor;
		if ( damage == 0 )
			return (0, 0);
		if ( save >= damage )
			return (1, damage - 1);
		return (damage - save, save);
	}

	static int Truncate( float value ) => (int)value;

	/// <summary>
	/// One player's <c>g_damageScale</c> under dynamic protection (<c>g_useDynamicProtection</c> 1, single player). In
	/// idPlayer::Damage (0x10075358..0x100753b8), for a hit with health to lose: below Veteran, when it's more than 500 ms
	/// after the last hit and the scale is above 0.25, the scale goes down 0.05 first. In Think (0x10083c62..0x10083cdd):
	/// each frame more than 500 ms after the last hit, a scale below 1 goes up 0.05, held to 1. The last hit's time is that
	/// of every hit that took health (0x10075446, 0x100754a4). At Veteran and Nightmare the scale is 1 (Spawn 0x10086fc8).
	/// Here the frames of going up are counted when the next hit comes instead of run each frame.
	/// </summary>
	public sealed class DynamicProtection
	{
		public float Scale { get; private set; } = 1;

		/// <summary>
		/// When the last hit was, and up to when going up was counted, in milliseconds: 0 at first, the game time of a map's
		/// start (the game's lastDmgTime is 0 for a new player, so nothing goes down in a map's first 500 ms: dhewm3, pistol
		/// hits at 200 and 250 ms took their whole 14 at Marine).
		/// </summary>
		int lastHit, counted;

		/// <summary>The game's frames are 60 a second.</summary>
		const double FrameMs = 1000.0 / 60;

		/// <summary>A hit that takes health, at a game time in milliseconds: gives the scale it's multiplied by (<see cref="Final"/>).</summary>
		public float Hit( int now, int skill )
		{
			// A clock that went back (a save of an earlier moment loaded): count from now, as a hit now.
			if ( now < lastHit || now < counted )
				lastHit = counted = now;
			if ( skill >= 2 )
			{
				Scale = 1;
				lastHit = counted = now;
				return Scale;
			}
			if ( Scale < 1 )
			{
				int from = Math.Max( counted, lastHit + 500 );
				// Frames strictly after lastHit + 500 and before now (this frame's own Think runs after the hit).
				int frames = now > from ? (int)((now - from - 1) / FrameMs) : 0;
				for ( int i = 0; i < frames && Scale < 1; i++ )
					Scale = MathF.Min( Scale + 0.05f, 1 );
			}
			if ( now > lastHit + 500 && Scale > 0.25f )
				Scale -= 0.05f;
			lastHit = counted = now;
			return Scale;
		}

		/// <summary>Back to 1, as at a player's spawn: a level's start counts as a hit now (nothing goes down for 500 ms).</summary>
		public void Reset( int now )
		{
			Scale = 1;
			lastHit = counted = now;
		}
	}
}
