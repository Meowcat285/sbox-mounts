using IdTech4.Formats;
using IdTech4.Weapons;

namespace IdTech4;

/// <summary>
/// The PDA (<c>weapon_pda</c>, script object <c>item_pda</c>) is a weapon like the others: its script raises it, and in its
/// Idle opens the screen through the owner's <c>openPDA</c>, waits while <c>inPDA</c>, then lowers it and selects the weapon
/// held before (<c>getPreviousWeapon</c>/<c>selectWeapon</c>). The screen is the owner's own, on their machine only
/// (<see cref="Doom3Pda"/>); what's on it is the session's (<see cref="Doom3Progression"/>), whose messages are here (a
/// component's static RPCs).
/// </summary>
public sealed partial class Doom3Weapon
{
	/// <summary>Whether it's the PDA.</summary>
	internal bool IsPda => string.Equals( Definition, WeaponDecls.Pda, StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// What was held before the PDA was taken out, which its Lower selects again: the game's previous weapon, set at a switch
	/// unless what's put away is the PDA itself or a weapon with <c>weaponN_toggle</c> (base gamex86.dll 0x10079f8d..0x10079fd6).
	/// Kept as the item, so that one that isn't a Doom 3 weapon (a Sandbox tool) is taken out again too.
	/// </summary>
	BaseInventoryItem previousItem;

	BaseInventoryComponent watchedInventory;

	/// <summary>
	/// Whether it needs the game's previous weapon: the PDA (its Lower selects it), the soul cube (FireWeapon selects it
	/// when the cube is fired, base gamex86.dll 0x1007927f) and Resurrection of Evil's artifact (its scripts and FireWeapon,
	/// d3xp 0x1008A97A, select it).
	/// </summary>
	bool RemembersPrevious => IsPda || string.Equals( Definition, WeaponScript.SoulCube, StringComparison.OrdinalIgnoreCase ) || IsArtifact;

	/// <summary>Resurrection of Evil's artifact, the passive one or a power (<c>weapon_bloodstone_*</c>).</summary>
	internal bool IsArtifact => Definition?.StartsWith( "weapon_bloodstone_", StringComparison.OrdinalIgnoreCase ) == true;

	/// <summary>The PDA and the soul cube watch their inventory's switches, on every machine, to know what was held before them.</summary>
	void WatchSwitches()
	{
		if ( !RemembersPrevious || Inventory is not { } inventory || watchedInventory == inventory )
			return;
		UnwatchSwitches();
		watchedInventory = inventory;
		inventory.ActiveItemChanged += OnActiveItemChanged;
	}

	void UnwatchSwitches()
	{
		if ( watchedInventory.IsValid() )
			watchedInventory.ActiveItemChanged -= OnActiveItemChanged;
		watchedInventory = null;
	}

	void OnActiveItemChanged( BaseInventoryItem old, BaseInventoryItem now )
	{
		if ( now != this || old == this || !old.IsValid() || IsToggle( old ) )
			return;
		previousItem = old;
	}

	/// <summary>Whether its player slot has <c>weaponN_toggle</c> (the flashlight, Resurrection of Evil's artifact).</summary>
	internal bool IsToggleWeapon => Weapon is { Slot: >= 0 } description && PlayerFlag( description.Slot, "toggle" );

	/// <summary>Whether a weapon is one the game doesn't remember as previous (<c>weaponN_toggle</c>: the flashlight's).</summary>
	bool IsToggle( BaseInventoryItem item ) =>
		(item as Doom3Weapon)?.IsPda == true || item is Doom3Weapon { Weapon: { Slot: >= 0 } description } && PlayerFlag( description.Slot, "toggle" );

	/// <summary>
	/// The PDA's <c>getPreviousWeapon</c> (0x100777b0): the previous weapon's entityDef, or with none the player's
	/// <c>def_weapon0</c> (the base game's fists, Resurrection of Evil's flashlight: d3xp 0x100844B4); "" when what was held
	/// isn't a Doom 3 weapon, which <c>selectWeapon</c> then takes back.
	/// </summary>
	string PdaPreviousWeapon => previousItem switch
	{
		Doom3Weapon weapon when weapon.IsValid() => weapon.Definition ?? "",
		{ } item when item.IsValid() => "",
		_ => Game?.Decls.Entities.GetValueOrDefault( "player_doommarine" ) is { } player
			&& Game.Decls.ValueOf( player, "def_weapon0" )?.Trim() is { Length: > 0 } first ? first : "weapon_fists",
	};

	/// <summary>
	/// The PDA's <c>selectWeapon</c> (0x10077860): a carried weapon by entityDef; otherwise what was held before it, whatever
	/// it is; with neither, the hands are emptied, so it isn't taken out again and its screen opened again by its Idle.
	/// </summary>
	void PdaSelectWeapon( string definition )
	{
		if ( FindCarried( definition ) is { } weapon && weapon != this )
			RequestSwitch( weapon );
		else if ( previousItem.IsValid() && previousItem != this && previousItem.Inventory == Inventory )
			RequestSwitch( previousItem );
		else
		{
			switchPending = true;
			switchTarget = null;
		}
	}

	bool IWeaponWorld.InPda => Doom3Pda.Get( Scene )?.IsOpenFor( this ) ?? false;

	void IWeaponWorld.TogglePda() => Doom3Pda.Get( Scene )?.Toggle( this );

	/// <summary>Its screen closes with it, whichever way it's put away (a switch, death, a drop, a seat's holster).</summary>
	void ClosePda()
	{
		if ( IsPda && Scene is { } scene && Doom3Pda.Get( scene ) is { } pda )
			pda.Close( this );
	}

	/// <summary>
	/// Picking the PDA up gives the session the personal PDA (the game's <c>give pda</c>, GivePDA with no name), so that its
	/// screen has its own entry; a map's <c>idPDAItem</c> will give its own (Phase 4). On the host, which owns the store.
	/// </summary>
	void GivePersonalPda()
	{
		if ( IsPda && (!Networking.IsActive || Networking.IsHost) && Game is { } game )
			Doom3Progression.Get( Scene )?.GivePda( game, "" );
	}

	// ---- The session's progression (Doom3Progression), over the network: plain strings, as mount types can't be sent.

	/// <summary>From a client: send it the store.</summary>
	[Rpc.Host]
	internal static void HostSendProgression()
	{
		if ( Sandbox.Game.ActiveScene is not { } scene || Rpc.Caller is not { } caller || Doom3Progression.Get( scene ) is not { } store )
			return;
		using ( Rpc.FilterInclude( caller ) )
			ReceiveProgression( store.Write() );
	}

	/// <summary>From the host: the whole store, to everyone after a change.</summary>
	internal static void BroadcastProgression( string data ) => ReceiveProgression( data );

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void ReceiveProgression( string data )
	{
		if ( Networking.IsHost || Sandbox.Game.ActiveScene is not { } scene )
			return;
		Doom3Progression.Get( scene )?.Read( data );
	}
}
