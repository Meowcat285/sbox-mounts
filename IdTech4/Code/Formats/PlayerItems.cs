using System.Collections.Generic;

namespace IdTech4.Formats;

/// <summary>
/// The game's rules for which map entities spawn at a skill, what health, armor and air items give, and how the player's air
/// drains and fills (gamex86.dll, read from the disassembly; base and Resurrection of Evil's where they differ).
/// </summary>
public static class PlayerItems
{
	/// <summary>
	/// The game's atoi (also its GetBool and GetInt): leading blanks, a sign, then digits; anything else ends it, nothing
	/// gives 0. One shipped map has <c>"not_hard" " 1"</c>, which is 1.
	/// </summary>
	public static int Atoi( string text )
	{
		if ( string.IsNullOrEmpty( text ) )
			return 0;
		int i = 0;
		while ( i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\n' || text[i] == '\r' || text[i] == '\v' || text[i] == '\f') )
			i++;
		bool negative = false;
		if ( i < text.Length && (text[i] == '-' || text[i] == '+') )
			negative = text[i++] == '-';
		long value = 0;
		while ( i < text.Length && text[i] >= '0' && text[i] <= '9' && value < int.MaxValue )
			value = value * 10 + (text[i++] - '0');
		return (int)(negative ? -Math.Min( value, (long)int.MaxValue + 1 ) : Math.Min( value, int.MaxValue ));
	}

	/// <summary>
	/// idGameLocal::InhibitEntitySpawn in single player (base 0x10038280, d3xp 0x1003c3a0), whether an entity with these
	/// keys isn't spawned at a skill (g_skill, 0 Recruit to 3 Nightmare).
	/// <para>
	/// Skill 0 reads <c>not_easy</c>, 1 <c>not_medium</c>, 2 and 3 <c>not_hard</c> (GetBool: atoi). Resurrection of Evil
	/// alone also reads <c>not_nightmare</c> at 3 when <c>not_hard</c> didn't already keep it out (Doom 3's dll has no
	/// such string, so its 68 shipped <c>not_nightmare</c> keys in Resurrection of Evil's maps only count there). Then, at
	/// 3, the classnames <c>item_medkit</c> and <c>item_medkit_small</c> (Resurrection of Evil also <c>moveable_item_medkit</c>
	/// and <c>moveable_item_medkit_small</c>) are kept out, compared ignoring case (0x10148440 / 0x10163140, the game's
	/// Icmp).
	/// </para>
	/// <para>
	/// Not done here, as the mount plays the campaign in multiplayer as if single player: in a multiplayer game the dll reads
	/// only <c>not_multiplayer</c> instead of the skill keys, and keeps out <c>weapon_bfg</c> and <c>weapon_soulcube</c>
	/// unless the server's si_weapon... (the flag at base 0x1043F420) says otherwise.
	/// </para>
	/// </summary>
	/// <param name="value">The entity's key values (null for one it doesn't have).</param>
	/// <param name="skill">0 to 3.</param>
	/// <param name="expansion">Resurrection of Evil's rule.</param>
	public static bool Inhibited( Func<string, string> value, int skill, bool expansion )
	{
		bool inhibited = skill switch
		{
			0 => Atoi( value( "not_easy" ) ) != 0,
			1 => Atoi( value( "not_medium" ) ) != 0,
			_ => Atoi( value( "not_hard" ) ) != 0,
		};
		if ( !inhibited && expansion && skill == 3 )
			inhibited = Atoi( value( "not_nightmare" ) ) != 0;
		if ( skill == 3 && value( "classname" ) is { } name )
		{
			if ( name.Equals( "item_medkit", StringComparison.OrdinalIgnoreCase ) || name.Equals( "item_medkit_small", StringComparison.OrdinalIgnoreCase ) )
				inhibited = true;
			else if ( expansion && (name.Equals( "moveable_item_medkit", StringComparison.OrdinalIgnoreCase ) || name.Equals( "moveable_item_medkit_small", StringComparison.OrdinalIgnoreCase )) )
				inhibited = true;
		}
		return inhibited;
	}

	/// <summary>
	/// Which of the four skills keep an entity out: bit N set when <see cref="Inhibited"/> is true at skill N. 0 for nearly
	/// everything, so it's what a built map keeps.
	/// </summary>
	public static int InhibitedSkills( Func<string, string> value, bool expansion )
	{
		int mask = 0;
		for ( int skill = 0; skill < 4; skill++ )
			if ( Inhibited( value, skill, expansion ) )
				mask |= 1 << skill;
		return mask;
	}

	/// <summary>The player's full air in tics, pm_air's default (Doom3.exe's cvar; idPlayer::Give and UpdateAir read it).</summary>
	public const int MaxAir = 1800;

	/// <summary>The player's health and stamina caps that Give checks: the inventory's maxHealth (player.def "maxhealth" 100) and 100.</summary>
	public const int MaxStamina = 100;

	/// <summary>The game's armor cap: player.def <c>maxarmor</c>. The mount caps at Sandbox's MaxArmour instead (the user's decision).</summary>
	public const int GameMaxArmor = 125;

	/// <summary>
	/// What one <c>inv_*</c> key of an item does to the player, as idPlayer::Give (base 0x10080ad0, d3xp 0x10092e80) and
	/// idInventory::Give (base 0x1007efe0) do it. The item is taken when any of its keys gives something (idPlayer::GiveItem
	/// 0x10080cb0). The caps are the caller's (see <see cref="MaxAir"/>, <see cref="GameMaxArmor"/>).
	/// </summary>
	public enum Stat { None, Health, Armor, Air, Stamina, Ammo, EnviroTime, Other }

	/// <summary>Which stat an item key (without its <c>inv_</c>) is, compared as the game does (ignoring case).</summary>
	public static Stat StatOf( string key )
	{
		if ( key.Equals( "health", StringComparison.OrdinalIgnoreCase ) ) return Stat.Health;
		if ( key.Equals( "armor", StringComparison.OrdinalIgnoreCase ) ) return Stat.Armor;
		if ( key.Equals( "air", StringComparison.OrdinalIgnoreCase ) ) return Stat.Air;
		if ( key.Equals( "stamina", StringComparison.OrdinalIgnoreCase ) ) return Stat.Stamina;
		if ( key.Equals( "enviroTime", StringComparison.OrdinalIgnoreCase ) ) return Stat.EnviroTime;
		if ( key.StartsWith( "ammo_", StringComparison.OrdinalIgnoreCase ) ) return Stat.Ammo;
		if ( key.Equals( "name", StringComparison.OrdinalIgnoreCase ) || key.Equals( "icon", StringComparison.OrdinalIgnoreCase ) || key.Equals( "item", StringComparison.OrdinalIgnoreCase ) )
			return Stat.None;
		return Stat.Other;
	}

	/// <summary>
	/// Health: refused at or over the cap; otherwise atoi of the value is added (0 is still taken: it returns true before
	/// adding), capped. Gives the new health, or null when refused.
	/// </summary>
	public static int? GiveHealth( int health, int cap, string value )
	{
		if ( health >= cap )
			return null;
		int amount = Atoi( value );
		return Math.Min( health + amount, cap );
	}

	/// <summary>Armor (idInventory::Give): refused at or over the cap; otherwise atoi added, capped.</summary>
	public static int? GiveArmor( int armor, int cap, string value )
	{
		if ( armor >= cap )
			return null;
		return Math.Min( armor + Atoi( value ), cap );
	}

	/// <summary>
	/// Air: refused at or over <see cref="MaxAir"/>; otherwise atoi of the value is a percentage of pm_air, added and
	/// truncated (ftol of airTics + value × pm_air × 0.01, single precision), capped. inv_air 50 gives 900 tics.
	/// </summary>
	public static int? GiveAir( int air, string value )
	{
		if ( air >= MaxAir )
			return null;
		float added = air + (float)(Atoi( value ) * MaxAir) * 0.01f;
		return Math.Min( (int)added, MaxAir );
	}

	/// <summary>
	/// idPlayer::UpdateAir (base 0x10073410, d3xp 0x10080460), one game tic (60 a second) for a living player: without air
	/// it loses 1 and stays at 0; with air it gains 2 up to <see cref="MaxAir"/>. Gives the new air and whether it just ran
	/// out this tic or was already out (when the game deals damage_noair, every <c>delay</c> seconds).
	/// </summary>
	public static int AirTic( int air, bool airless, out bool empty )
	{
		if ( airless )
		{
			air--;
			empty = air < 0;
			return Math.Max( air, 0 );
		}
		empty = false;
		return Math.Min( air + 2, MaxAir );
	}

	/// <summary>The HUD's <c>player_air</c>: airTics × 100 / pm_air, an integer.</summary>
	public static int AirPercent( int air ) => air * 100 / MaxAir;

	/// <summary>
	/// The keys of an item an entity gives: its entityDef's <c>inv_*</c> keys with the map entity's own overriding them
	/// (idItem::GetAttributes 0x1004b510, prefix stripped), in the def's order then the entity's new ones.
	/// </summary>
	public static List<(string Key, string Value)> Attributes( IEnumerable<KeyValuePair<string, string>> keys )
	{
		var list = new List<(string, string)>();
		var index = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (key, value) in keys )
		{
			if ( !key.StartsWith( "inv_", StringComparison.OrdinalIgnoreCase ) )
				continue;
			var name = key[4..];
			if ( index.TryGetValue( name, out int at ) )
				list[at] = (name, value);
			else
			{
				index[name] = list.Count;
				list.Add( (name, value) );
			}
		}
		return list;
	}
}
