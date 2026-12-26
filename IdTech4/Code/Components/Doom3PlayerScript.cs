using IdTech4.Scripting;
using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// A player as map scripts see it: <c>$player1</c>, <c>$player2</c>…, what a trace that hits a player gives, and the toucher
/// a trigger passes on. Each is an entity named <c>player</c> and its slot, whose events are answered from that player's
/// object, looked up again on each call (Sandbox may make a new one when a player respawns).
/// </summary>
/// <remarks>
/// <para>
/// The game's single player is <c>player1</c> (its multiplayer clients are player1 to player4 in join order, but its
/// campaign scripts only name player1). Here <c>player1</c> is the host's player, or with none the first; every other
/// player gets the next free slot the first time a script reaches them, and keeps it for the session (by connection).
/// So a campaign script asking about <c>$player1</c> gets the host's player, and one given a player by a trace or trigger
/// gets the player who was really there; some bosses' own scripts get the nearest one
/// (<see cref="IsNearestFor"/>). Triggers' <c>entityname</c> filters still take every player as <c>player1</c> (<see cref="Doom3TriggerBase"/>), so that a filter for the campaign's player lets any player through.
/// </para>
/// <para>
/// Events answered: <c>getHealth</c> and <c>setHealth</c> (idEntity's, base gamex86.dll; <c>enableDamage</c> is only
/// idMoveable's), the key events from the <c>player_doommarine</c> def (spawnclass <c>idPlayer</c>), origin, angles, view
/// angles, velocity, whose enemy the player is (<c>hasEnemies</c>, <c>nextEnemy</c>, <c>closestEnemyToPoint</c>),
/// <c>isPowerupActive</c>, <c>startSoundShader</c>, <c>giveInventoryItem</c> and
/// <c>removeInventoryItem</c>, and through the held weapon's script what weapon scripts
/// ask of their owner. <c>remove</c>, <c>hide</c>, <c>show</c> and binding are ignored (no map script does them to the
/// player; alphalabs3's crane checks the spawnclass before it removes). Anything else is left unanswered and counted under
/// <c>idPlayer</c> in the coverage report (Resurrection of Evil's <c>setPowerupTime</c>, for its suit's air).
/// </para>
/// </remarks>
sealed class Doom3PlayerScript : IScriptEventHandler
{
	/// <summary>Saved script state numbers players from this up (map entities are numbered from 0 by the map file).</summary>
	public const int SaveNumberBase = 1_000_000;

	/// <summary>
	/// Whether a saved number is a player's: what's spawned on a map can have a higher one, from
	/// <see cref="Doom3Spawner.OutsideMapNumbers"/> up, if something was spawned outside any map before.
	/// </summary>
	internal static bool IsSaveNumber( int number ) => number is > SaveNumberBase and < Doom3Spawner.OutsideMapNumbers;

	/// <summary>
	/// The script objects for which <c>$player1</c> is whichever living player is nearest: bosses of Resurrection of Evil that
	/// turn on, follow and land next to the only player there is.
	/// </summary>
	static readonly HashSet<string> nearestFor = ["monster_hunter_helltime", "monster_hunter_invul", "monster_hunter_berserk", "monster_boss_maledict"];

	internal static bool IsNearestFor( ScriptEntity asks ) => asks?.ObjectType is { } type && nearestFor.Contains( type.Name );

	readonly Doom3ScriptSystem system;

	public int Slot { get; }

	public ScriptEntity Script { get; }

	/// <summary>The connection it belongs to (empty for the host's slot, which follows the host's player).</summary>
	public Guid Connection { get; }

	Doom3PlayerScript( Doom3ScriptSystem system, int slot, Guid connection )
	{
		this.system = system;
		Slot = slot;
		Connection = connection;
		Script = new ScriptEntity( $"player{slot}", this );
	}

	public string Kind => "idPlayer";

	/// <summary>The player's object now, or null when that player isn't there.</summary>
	public GameObject Player
	{
		get
		{
			if ( Slot == 1 )
				return system.LocalPlayer;
			if ( found.IsValid() && foundAt == Time.NowDouble )
				return found;
			(found, foundAt) = (null, Time.NowDouble);
			foreach ( var player in system.Scene.GetAllComponents<PlayerController>() )
				if ( player.IsValid() && player.Network.Owner?.Id == Connection )
					return found = player.GameObject;
			return null;
		}
	}

	GameObject found;
	double foundAt;

	/// <summary>
	/// Who gets what a map's script does to this player: every player there is for <c>$player1</c>, the only one the campaign
	/// knows, with the host's first.
	/// </summary>
	GameObject[] Everyone()
	{
		var own = Player;
		return Slot != 1 ? own is null ? [] : [own]
			: [.. system.Scene.GetAllComponents<PlayerController>().Where( x => x.IsValid() ).Select( x => x.GameObject ).OrderByDescending( x => x == own )];
	}

	public bool TryCall( ref ScriptCall c )
	{
		var go = Player;
		var controller = go?.Components.Get<PlayerController>();
		var vitals = go?.Components.GetInDescendantsOrSelf<IDamageable>() is { MaxHealth: > 0 } d ? d : null;
		switch ( c.Name )
		{
			// idEntity's (table 0x101e2510; players have no others): getHealth 0x100be6d0, the health as a float; setHealth
			// 0x100bfb40, ftol of the value (and fl.takedamage on, which players always have here). It doesn't kill.
			case "getHealth":
				c.Return( MathF.Truncate( vitals?.Health ?? 0 ) );
				return true;
			case "setHealth":
				if ( vitals is not null && Networking.IsHost )
					vitals.Health = (int)c.Float( 0 );
				return true;
			// recycling2's cough and Resurrection of Evil's item sounds: a one-off sound where the player is, for everyone. The
			// game plays it on the player's voice channel and returns its length; here it's not on a channel and gives 0.
			case "startSoundShader":
				if ( go is not null && system.AnyGame is { } game )
					Doom3Projectile.PlayAt( game.Ident, c.String( 0 ), go.WorldPosition + Vector3.Up * 64 );
				c.Return( 0f );
				return true;
			// Resurrection of Evil's (d3xp 0x1008a110, 0x10091ac0): an entity of the class is made for the player, who gets it
			// whatever it is, and the item of a name goes, where "Pwr Cell" is the power cells' name in every language. What
			// all players carry together is given once.
			case "giveInventoryItem":
				foreach ( var player in Everyone() )
					if ( Doom3Spawner.Get( system.Scene )?.GiveTo( player, c.String( 0 ) ) == true )
						break;
				return true;
			case "removeInventoryItem":
			{
				var item = c.String( 0 );
				if ( string.Equals( item, "Pwr Cell", StringComparison.OrdinalIgnoreCase ) && system.AnyGame is { } named )
					item = named.Localize( "#str_00101056" );
				Doom3Progression.Get( system.Scene )?.RemoveItem( item );
				return true;
			}
			// 0x10077860, which erebus1 and erebus2 ask for the pistol and the artifact: a weapon the player carries. Asked by
			// a map script it's for every player who has it, whatever they hold; a held weapon's own script asks its owner itself.
			case "selectWeapon":
			{
				var definition = c.String( 0 );
				foreach ( var player in Everyone() )
					if ( player.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants ) is { } inventory
						&& inventory.Items.FirstOrDefault( x => x is Doom3Weapon weapon && definition.Equals( weapon.Definition, StringComparison.OrdinalIgnoreCase ) ) is { } chosen )
						inventory.Switch( chosen );
				return true;
			}
			// What would hide, move or remove the game's own player; no map script does that to the player.
			case "remove" or "hide" or "show" or "bind" or "bindPosition" or "unbind":
				return true;
			case "getKey":
				c.Return( Key( c.String( 0 ) ) ?? "" );
				return true;
			case "getFloatKey":
				c.Return( Doom3EntityEvents.LeadingNumber( Key( c.String( 0 ) ), false ) );
				return true;
			case "getIntKey":
				c.Return( Doom3EntityEvents.LeadingNumber( Key( c.String( 0 ) ), true ) );
				return true;
			case "getVectorKey":
				c.Return( Doom3EntityEvents.Vector( Key( c.String( 0 ) ) ) );
				return true;
			// A player is never bound, so its origin is its world origin: the feet.
			case "getOrigin" or "getWorldOrigin":
				c.Return( go?.WorldPosition ?? Vector3.Zero );
				return true;
			case "getAngles":
			{
				var angles = go?.WorldRotation.Angles() ?? default;
				c.Return( new Vector3( angles.pitch, angles.yaw, angles.roll ) );
				return true;
			}
			case "getViewAngles":
			{
				var angles = controller?.EyeAngles ?? default;
				c.Return( new Vector3( angles.pitch, angles.yaw, angles.roll ) );
				return true;
			}
			case "getLinearVelocity":
				c.Return( controller?.Velocity ?? Vector3.Zero );
				return true;
			// idActor's (0x10012090, 0x100120a0 and 0x10012170): whose enemy the player is, which characters who help them ask.
			case "hasEnemies":
				c.Return( Doom3Actors.Get( system.Scene )?.HasEnemies( Script ) == true );
				return true;
			case "nextEnemy":
				c.Return( Doom3Actors.Get( system.Scene )?.NextEnemy( Script, c.Entity( 0 ) ) );
				return true;
			case "closestEnemyToPoint":
				c.Return( Doom3Actors.Get( system.Scene )?.ClosestEnemy( Script, c.Vector( 0 ) ) );
				return true;
			// d3xp 0x1007A870; the mount's power numbers are the game's.
			case "isPowerupActive":
				c.Return( go is not null && Doom3Powers.Has( go, (int)c.Float( 0 ) ) ? 1f : 0f );
				return true;
			// d3xp 0x10084350, as erebus6 begins: nobody's helltime goes on there.
			case "stopHelltime":
				Doom3Powers.Get( system.Scene )?.End( Doom3Powers.Helltime );
				return true;
			case "getWeaponEntity":
				c.Return( weapon ??= new ScriptEntity( $"{Script.Name}_weapon", new WeaponEvents { Of = this } ) );
				return true;
			// d3xp 0x100841b0, 0x10084250: the player's hands are empty through a cinematic, during which players go on here.
			case "enableWeapon" or "disableWeapon":
			// d3xp 0x1007a500, 0x1007a520: a glow over the view, which isn't drawn.
			case "toggleBloom" or "setBloomParms":
				return true;
		}
		// The rest of what scripts ask of a player is what weapon scripts ask of their owner (getButtons, selectWeapon,
		// getCurrentWeapon, weaponAvailable…): the held Doom 3 weapon's script answers it where it runs, which is the weapon
		// owner's machine, so on the host for the host's own player only.
		return HeldScript is { } held && held.Owner.Handler.TryCall( ref c );
	}

	/// <summary>The script of the Doom 3 weapon in the player's hands, if it runs here.</summary>
	Weapons.WeaponScript HeldScript =>
		(Player?.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants )?.ActiveItem as Doom3Weapon)?.Script;

	/// <summary>The player's weapon entity, which in the game is one and the same whatever is in their hands.</summary>
	ScriptEntity weapon;

	sealed class WeaponEvents : IScriptEventHandler
	{
		public Doom3PlayerScript Of;

		public string Kind => "idWeapon";

		public bool TryCall( ref ScriptCall c )
		{
			// d3xp 0x100b53c0, from erebus2's map script alone. It goes for everybody's grabber, held now or not.
			if ( c.Name == "grabberGrabDistance" )
			{
				Of.system.GrabDistance = c.Float( 0 );
				return true;
			}
			return Of.HeldScript is { } held && held.Entity.Handler.TryCall( ref c );
		}
	}

	/// <summary>A key of the player's entity: its name and spawn class, else the <c>player_doommarine</c> def's.</summary>
	string Key( string key )
	{
		if ( string.Equals( key, "name", StringComparison.OrdinalIgnoreCase ) )
			return Script.Name;
		if ( string.Equals( key, "classname", StringComparison.OrdinalIgnoreCase ) )
			return "player_doommarine";
		if ( system.AnyGame is not { } game || game.Decls.Entities.GetValueOrDefault( "player_doommarine" ) is not { } def )
			return string.Equals( key, "spawnclass", StringComparison.OrdinalIgnoreCase ) ? "idPlayer" : null;
		return game.SpawnArgOf( def, key );
	}

	/// <summary>The players scripts have reached in a scene, by slot.</summary>
	internal sealed class Registry
	{
		readonly Doom3ScriptSystem system;
		readonly List<Doom3PlayerScript> slots = [];

		public Registry( Doom3ScriptSystem system ) => this.system = system;

		Doom3PlayerScript Slot( int slot, Guid connection )
		{
			while ( slots.Count < slot )
				slots.Add( null );
			return slots[slot - 1] ??= new Doom3PlayerScript( system, slot, connection );
		}

		/// <summary>A player's entity, giving them a slot if they haven't one.</summary>
		public ScriptEntity EntityOf( GameObject player )
		{
			if ( Doom3Entity.PlayerOf( player ) is not { } controller )
				return null;
			if ( controller.GameObject == system.LocalPlayer )
				return Slot( 1, Guid.Empty ).Script;
			var id = controller.Network.Owner?.Id ?? controller.GameObject.Id;
			foreach ( var known in slots )
				if ( known is { Slot: > 1 } && known.Connection == id )
					return known.Script;
			return Slot( Math.Max( slots.Count, 1 ) + 1, id ).Script;
		}

		/// <summary><c>$playerN</c>: everyone there is given a slot first, so that every player can be named.</summary>
		public ScriptEntity Find( string name )
		{
			if ( name is null || !name.StartsWith( "player", StringComparison.OrdinalIgnoreCase )
				|| !int.TryParse( name.AsSpan( 6 ), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int slot ) || slot < 1 )
				return null;
			foreach ( var player in system.Scene.GetAllComponents<PlayerController>() )
				if ( player.IsValid() )
					EntityOf( player.GameObject );
			return slot <= slots.Count && slots[slot - 1] is { } found && found.Player is not null ? found.Script : null;
		}

		/// <summary>
		/// The entity of a slot from a saved state: player1 always (the host's player); another slot only if it's still known
		/// this session, else a removed stand-in (connections aren't the same after a load), as for an entity a save can't name.
		/// </summary>
		public ScriptEntity FromSave( int number )
		{
			int slot = number - Doom3PlayerScript.SaveNumberBase;
			if ( slot == 1 )
				return Slot( 1, Guid.Empty ).Script;
			return (slot > 1 && slot <= slots.Count ? slots[slot - 1]?.Script : null) ?? new ScriptEntity( $"player{slot}" ) { IsRemoved = true };
		}
	}
}
