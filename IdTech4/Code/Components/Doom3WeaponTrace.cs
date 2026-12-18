using IdTech4.Weapons;

namespace IdTech4;

/// <summary>
/// A debugging tool: plays a <c>doom3-weapon-capture</c> trace file's input (<c>give</c>, <c>weapon</c>, <c>hold attack</c>,
/// <c>press reload</c>) on the local player's Doom 3 weapons, one tic per weapon frame, and writes what they do in the
/// capture's schema to a <c>timeline.jsonl</c>, so the mount can be compared with dhewm3 on the same input. Only active
/// while a trace runs (<c>doom3_weapon_trace</c>). On the host, like dhewm3's player it starts with the fists, the pistol
/// and the flashlight and 48 bullets, the fists taken out at tic -1; on a client it plays the input on what's carried.
/// For multiplayer tests it can also count, once asked to (<see cref="StartCounting"/>), what crosses the network.
/// </summary>
/// <remarks>
/// Its console commands are declared on <see cref="Doom3Weapon"/>: a mount's assembly only lists exposed types (components
/// and the like), and commands on a plain class aren't found.
/// </remarks>
public sealed class Doom3WeaponTrace
{
	internal static Doom3WeaponTrace Active { get; private set; }

	/// <summary>Whether a trace is running.</summary>
	public static bool IsRunning => Active is not null;

	/// <summary>What multiplayer tests count on a machine: projectiles it launched as the host, and sounds and flashes of another machine's weapon script.</summary>
	public sealed class Counts
	{
		public int HostProjectiles, RemoteSounds, RemoteFlashes;

		public override string ToString() => $"projectiles={HostProjectiles} remoteSounds={RemoteSounds} remoteFlashes={RemoteFlashes}";
	}

	/// <summary>The counts, or null (nothing's counted) until <see cref="StartCounting"/>.</summary>
	public static Counts Counting { get; private set; }

	/// <summary>Start counting on this machine, from zero (for tests through <c>run_csharp</c>).</summary>
	public static void StartCounting() => Counting = new Counts();

	/// <summary>The counts so far, as text.</summary>
	public static string CountsText => Counting?.ToString() ?? "not counting";

	/// <summary>For tests: each Doom 3 weapon in an inventory, its script's state and its ammo as this machine sees them.</summary>
	public static string[] Describe( BaseInventoryComponent inventory ) =>
		inventory is null ? [] : inventory.Items.OfType<Doom3Weapon>().Select( x => x.DebugState ).ToArray();

	readonly WeaponTrace trace;
	readonly WeaponTimeline timeline;
	readonly TextWriter writer;
	readonly BaseInventoryComponent inventory;
	readonly IdTech4Mount mount;
	readonly string path;
	int tic = -2;
	Action finished;

	/// <summary>Played on a client: the host starts its inventory and does its gives (<see cref="HostClientAction"/>).</summary>
	bool onClient;

	/// <summary>The weapon out and the one out before it, for <c>weaponN_toggle</c>.</summary>
	Doom3Weapon currentActive, previousActive;

	Doom3WeaponTrace( WeaponTrace trace, TextWriter writer, BaseInventoryComponent inventory, IdTech4Mount mount, string path )
	{
		this.trace = trace;
		this.writer = writer;
		this.inventory = inventory;
		this.mount = mount;
		this.path = path;
		timeline = new WeaponTimeline( writer );
	}

	/// <summary>The <c>doom3_weapon_trace</c> command (declared on <see cref="Doom3Weapon"/>): paths in the data folder.</summary>
	internal static void Start( string traceFile, string outputFolder )
	{
		if ( !FileSystem.Data.FileExists( traceFile ) )
		{
			Log.Warning( $"doom3_weapon_trace: no {traceFile} in the data folder" );
			return;
		}
		FileSystem.Data.CreateDirectory( outputFolder );
		var file = $"{outputFolder.TrimEnd( '/' )}/timeline.jsonl";
		var text = new StringWriter();
		Begin( FileSystem.Data.ReadAllText( traceFile ), text, file, () => FileSystem.Data.WriteAllText( file, text.ToString() ) );
	}

	/// <summary>Start playing a trace's text, writing its timeline to a writer (closed when it's done, then <paramref name="finished"/> called).</summary>
	/// <param name="mountIdent">Whose weapons: <c>doom3</c>, or <c>d3xp</c> for Resurrection of Evil's (dhewm3 <c>-game d3xp</c>).</param>
	public static void Begin( string traceText, TextWriter output, string label, Action finished = null, string mountIdent = "doom3" )
	{
		Active?.Finish( "replaced" );
		var player = Game.ActiveScene?.GetAllComponents<PlayerController>().FirstOrDefault( x => !x.IsProxy );
		var inventory = player?.GetComponentInChildren<BaseInventoryComponent>( true ) ?? player?.GetComponentInParent<BaseInventoryComponent>( true );
		if ( inventory is null || Sandbox.Mounting.Directory.Get( mountIdent ) is not IdTech4Mount mount )
		{
			Log.Warning( $"doom3_weapon_trace: no local player with an inventory, or no {mountIdent} mount" );
			output.Dispose();
			return;
		}
		var trace = WeaponTrace.Parse( traceText );
		foreach ( var error in trace.Errors )
			Log.Warning( $"doom3_weapon_trace: {error}" );
		var run = new Doom3WeaponTrace( trace, output, inventory, mount, label ) { finished = finished, onClient = !Networking.IsHost };
		if ( run.onClient )
		{
			// A client asks the host to start its inventory as a host trace starts its own, and to do its gives at their tic,
			// so a client's timeline lines up with a host's on the same trace. Switches go through the host as usual. Its
			// weapon clock starts at 0 too, as the host's and dhewm3's do: script times are floats (sys.getTime() + a fire
			// rate), so they round by the clock's size. A client's clock left running (15 s and more since it joined) would make
			// the machinegun's next_attack land a tic early every other shot (every 6 tics where dhewm3 alternates 6 and 7).
			// The weapons it holds now are taken away by the host's start, so a script waiting on the old clock doesn't matter.
			HostClientAction( mountIdent, "start", "" );
			Doom3ScriptSystem.Get( inventory.Scene )?.ResetWeaponClock();
			Active = run;
			Log.Info( $"doom3_weapon_trace (client): {trace.DurationTics} tics, writing {label}" );
			return;
		}

		run.Prepare();
		// Every Doom 3 weapon is new by now, so no script waits on the clock.
		Doom3ScriptSystem.Get( inventory.Scene )?.ResetWeaponClock();
		Active = run;
		Log.Info( $"doom3_weapon_trace: {trace.DurationTics} tics, writing {label}" );
	}

	/// <summary>
	/// dhewm3's player_doommarine: the fists, the pistol and the flashlight, 48 bullets; the fists taken out. Doom 3 weapons
	/// carried from before (an earlier trace) go first. Host only.
	/// </summary>
	void Prepare()
	{
		inventory.ForceHolster();
		foreach ( var old in inventory.Items.OfType<Doom3Weapon>().ToArray() )
			inventory.Remove( old );
		foreach ( var type in mount.AmmoTypes() )
			inventory.SetAmmo( type, 0 );
		foreach ( var weapon in new[] { "weapon_fists", "weapon_pistol", "weapon_flashlight" } )
			Give( weapon, false );
		if ( mount.FindAmmo( "ammo_bullets" ) is { } bullets )
			SetCount( bullets, 48 );
		inventory.ForceHolster();
		if ( Find( "weapon_fists" ) is { } fists )
			inventory.Switch( fists );
	}

	/// <summary>A client's trace start and gives, sent to the host (through <see cref="Doom3Weapon.HostTraceAction"/>).</summary>
	static void HostClientAction( string mountIdent, string action, string argument ) => Doom3Weapon.HostTraceAction( mountIdent, action, argument );

	/// <summary>
	/// On the host: a client's trace start and gives, done on that client's inventory. The RPC is on <see cref="Doom3Weapon"/>:
	/// static RPCs are found only on the types a mount's assembly lists (components), not on this class.
	/// </summary>
	internal static void DoClientAction( Connection caller, string mountIdent, string action, string argument )
	{
		var player = Game.ActiveScene?.GetAllComponents<PlayerController>().FirstOrDefault( x => x.Network.Owner is { } owner && owner.Id == caller?.Id );
		var inventory = player?.GetComponentInChildren<BaseInventoryComponent>( true ) ?? player?.GetComponentInParent<BaseInventoryComponent>( true );
		if ( inventory is null || Sandbox.Mounting.Directory.Get( mountIdent ) is not IdTech4Mount mount )
		{
			Log.Warning( $"doom3_weapon_trace: no player with an inventory for {caller?.DisplayName}, or no {mountIdent} mount" );
			return;
		}
		var helper = new Doom3WeaponTrace( WeaponTrace.Parse( "" ), TextWriter.Null, inventory, mount, "client" );
		if ( action == "start" )
			helper.Prepare();
		else if ( action == "give" )
			helper.Give( argument, !argument.StartsWith( "weapon_bloodstone_active", StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>The <c>doom3_weapon_trace_stop</c> command (declared on <see cref="Doom3Weapon"/>).</summary>
	internal static void Stop() => Active?.Finish( "stopped" );

	Doom3Weapon Find( string definition ) =>
		inventory.Items.OfType<Doom3Weapon>().FirstOrDefault( x => x.Definition?.Equals( definition, StringComparison.OrdinalIgnoreCase ) == true );

	/// <summary>The <c>give</c> command: a weapon not carried yet is picked up (and, as the game does, switched to); one carried gives its ammo.</summary>
	bool Give( string definition, bool switchTo )
	{
		if ( definition == "ammo" )
		{
			// Every kind of ammo to its most, counting what's in the clips as the game does. dhewm3's clips are full by then (a
			// weapon given has a full clip in the game's inventory, which the trace's raise shows: the machine gun's 60 with 10
			// bullets given), where the mount's load from what's carried: they're filled first.
			foreach ( var weapon in inventory.Items.OfType<Doom3Weapon>() )
				if ( weapon.UsesPrimaryClip )
					weapon.Clip1 = weapon.ClipMaxSize;
			foreach ( var weapon in inventory.Items.OfType<Doom3Weapon>() )
				if ( weapon.PrimaryAmmoType is { } type )
					SetCount( type, type.MaxReserve );
			return true;
		}
		// An ammo item (ammo_bloodstone_normal): its inv_ammo_* twice, as dhewm3's give does (0 → 2000 → 3000, the cap, of the
		// artifact's charge for its 1000).
		if ( definition.StartsWith( "ammo_", StringComparison.OrdinalIgnoreCase )
			&& mount.Decls.Entities.GetValueOrDefault( definition.ToLowerInvariant() ) is { } ammoItem )
		{
			bool any = false;
			foreach ( var key in ammoItem.Values.Keys.Where( k => k.StartsWith( "inv_ammo_", StringComparison.OrdinalIgnoreCase ) ) )
				if ( mount.FindAmmo( key["inv_".Length..] ) is { } type && int.TryParse( mount.Decls.ValueOf( ammoItem, key )?.Trim(), out int amount ) )
				{
					inventory.GiveAmmo( type, amount * 2 );
					any = true;
				}
			return any;
		}
		// dhewm3's give calls the item's pickup twice (see AgentTraces.md), so its ammo comes twice: 10 grenades, not 5.
		if ( Find( definition ) is { } carried )
		{
			if ( carried.PrimaryAmmoType is { } type && carried.Weapon is { } description )
				inventory.GiveAmmo( type, description.StartingAmmo * 2 );
			return true;
		}
		if ( mount.FindWeapon( definition ) is null )
			return false;
		var item = inventory.Pickup( $"mount://{mount.Ident}/{IdTech4Mount.WeaponPath( definition )}" );
		if ( item is null )
			return false;
		if ( item is Doom3Weapon given && given.PrimaryAmmoType is { } ammo && given.Weapon is { } def && switchTo )
			inventory.GiveAmmo( ammo, def.StartingAmmo );
		if ( switchTo )
			inventory.Switch( item );
		return true;
	}

	/// <summary>Make what's carried of a kind of ammo so much in the game's terms: the reserve less what the clips of weapons using it hold.</summary>
	void SetCount( BaseAmmoResource type, int count )
	{
		int clips = inventory.Items.OfType<Doom3Weapon>().Where( x => x.PrimaryAmmoType == type && x.UsesPrimaryClip ).Sum( x => Math.Max( x.Clip1, 0 ) );
		inventory.SetAmmo( type, Math.Max( 0, count - clips ) );
	}

	/// <summary>Before a weapon frame: this tic's actions and held buttons.</summary>
	internal void BeforeFrame( Doom3ScriptSystem system )
	{
		tic++;
		timeline.Tic = tic;
		timeline.Ms = (int)Math.Floor( tic * 1000.0 / 60 );
		if ( !inventory.IsValid() )
		{
			Finish( "the player's gone" );
			return;
		}
		if ( tic < 0 )
			return;
		bool reload = false;
		foreach ( var action in trace.ActionsAt( tic ) )
		{
			bool ok = true;
			string error = null;
			var argument = action.Args.Length > 0 ? action.Args[0] : "";
			switch ( action.Name )
			{
				case "give" when onClient:
					HostClientAction( mount.Ident, "give", argument );
					break;
				case "give":
					// Resurrection of Evil's artifact powers aren't switched to (dhewm3 -game d3xp: given, the artifact stays out).
					ok = Give( argument, !argument.StartsWith( "weapon_bloodstone_active", StringComparison.OrdinalIgnoreCase ) );
					break;
				case "weapon":
					// The active weapon chosen again (while it's lowered for another) is raised again, as the game's ideal weapon
					// going back; Sandbox's inventory doesn't ask the weapon about that, so it's told directly. One with
					// weaponN_toggle chosen while it's out puts the previous one back (dhewm3 -game d3xp: the artifact's).
					if ( Find( argument ) is { } weapon )
					{
						if ( weapon == inventory.ActiveItem && weapon.IsToggleWeapon && previousActive.IsValid() && previousActive.Inventory == inventory )
							inventory.Switch( previousActive );
						else if ( weapon == inventory.ActiveItem )
							weapon.Reselect();
						else
							inventory.Switch( weapon );
					}
					else
						(ok, error) = (false, $"{argument} isn't carried");
					break;
				case "press":
					reload |= argument.Equals( "reload", StringComparison.OrdinalIgnoreCase );
					break;
				default:
					(ok, error) = (false, $"'{action.Name}' isn't played");
					break;
			}
			timeline.Input( action.Name, ok, error );
		}
		bool attack = trace.IsHeld( "attack", tic );
		foreach ( var weapon in inventory.Items.OfType<Doom3Weapon>() )
			weapon.DebugInput = (attack, reload && weapon.IsActive);
	}

	/// <summary>
	/// After a weapon frame: the active weapon's sample. On a client the inventory's active item can still be a weapon the
	/// host has destroyed (a client trace's start, which takes the weapons carried away on the host): its GameObject is gone
	/// before the host's change of active item arrives, and reading its ammo would throw (Reserve, through Sample). Nothing
	/// is sampled until a live weapon is out.
	/// </summary>
	internal void AfterFrame( Doom3ScriptSystem system )
	{
		if ( tic >= 0 && inventory.IsValid() && inventory.ActiveItem is Doom3Weapon active && active.IsValid() )
		{
			timeline.Weapon( active.Sample( system.WeaponTimeMs ) );
			if ( active != currentActive )
				(previousActive, currentActive) = (currentActive, active);
		}
		if ( tic + 1 >= trace.DurationTics )
			Finish( "duration" );
	}

	bool Records( Doom3Weapon weapon ) => weapon.IsValid() && weapon.Inventory == inventory;

	internal void WeaponState( Doom3Weapon weapon, string state )
	{
		if ( Records( weapon ) )
			timeline.WeaponState( weapon.Definition, state );
	}

	internal void SoundStart( Doom3Weapon weapon, string shader, int channel, string entity = "player1_weapon" )
	{
		if ( Records( weapon ) )
			timeline.SoundStart( shader, channel, entity );
	}

	internal void SoundStop( Doom3Weapon weapon, int channel )
	{
		if ( Records( weapon ) )
			timeline.SoundStop( channel );
	}

	internal void Projectile( Doom3Weapon weapon, string def, Vector3 fromEye, Vector3 direction, float speed )
	{
		if ( Records( weapon ) )
			timeline.Projectile( def, fromEye, direction, speed );
	}

	void Finish( string why )
	{
		if ( Active == this )
			Active = null;
		if ( inventory.IsValid() )
			foreach ( var weapon in inventory.Items.OfType<Doom3Weapon>() )
				weapon.DebugInput = null;
		writer.Flush();
		finished?.Invoke();
		writer.Dispose();
		Log.Info( $"doom3_weapon_trace: done ({why}) at tic {tic}, {path}" );
	}
}
