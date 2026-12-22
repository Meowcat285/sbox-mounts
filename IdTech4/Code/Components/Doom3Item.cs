using IdTech4.Formats;
using Sandbox.Diagnostics;
using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// A map's <c>idItem</c> or <c>idMoveableItem</c> that gives health, armor, air or ammo (medkits, armor, air canisters,
/// backpacks, and Resurrection of Evil's <c>moveable_item_*</c> and <c>moveable_ammo_*</c>), as the game gives them: every
/// <c>inv_*</c> key of the item goes to the player and the item is taken when any of them gave something (idPlayer::GiveItem
/// base gamex86.dll 0x10080cb0, idPlayer::Give 0x10080ad0, idInventory::Give 0x1007efe0; see <see cref="PlayerItems"/>).
/// Health is capped by the player's MaxHealth, as the game caps it by maxhealth (100); armor by Sandbox's MaxArmour (100)
/// where the game's is 125; air goes to <see cref="Doom3Air"/>.
/// <para>
/// Its class or keys can make it one of the session's things instead (<see cref="Doom3Progression"/>), which the first
/// player to touch it takes for everyone, always: a PDA (idPDAItem and idMoveablePDAItem, 0x1004ad70), a video disk
/// (idVideoCDItem, 0x1004ac80), or an item that's carried (<c>inv_carry</c>, GiveInventoryItem 0x10080f50: keycards, power
/// cells).
/// </para>
/// <para>
/// When it's touched: idItem's trigger is the entity's own box (<c>size</c> or <c>mins</c>/<c>maxs</c>), or a cube of
/// ±<c>triggersize</c> about its origin when that's set (idItem::Spawn 0x1004a3f6); idMoveableItem's is that cube with
/// <c>triggersize</c> 16 by default (0x1004c0bc), and so is idMoveablePDAItem's. <c>triggerFirst</c> or <c>no_touch</c> keep touch from taking it (canPickUp);
/// being activated takes it for the activating player, or, for one with <c>triggerFirst</c> that can't be picked up yet,
/// lets it be touched from then on (Event_Trigger 0x1004a9a0). A dead player takes nothing. Taking it plays
/// <c>snd_acquire</c>, activates its targets with the player, and removes it (the game hides it and removes it 5 s later).
/// </para>
/// <para>
/// On the host only, touched by every player: the campaign's progression is shared, so it's gone for everyone (and doesn't
/// respawn, which the game's items do only in multiplayer, after <c>respawn</c> seconds). Single player's items neither spin
/// nor bob unless they have <c>spin</c>, which no shipped campaign item has, and that isn't done.
/// </para>
/// <para>
/// The map's weapons and ammo are idItems too and have one beside their <see cref="Doom3Weapon"/> or <see cref="Doom3Ammo"/>,
/// which finds out who touches it and what they get (so <see cref="Gives"/> is empty). This says whether it can be taken and
/// does what follows. dhewm3: a weapon or ammo box that gives nothing, as its ammo is full, stays and activates nothing; a
/// weapon that's carried already and gives ammo is taken like a new one.
/// </para>
/// </summary>
[Title( "Doom 3 Item" ), Category( "Doom 3" ), Icon( "medical_services" )]
public sealed class Doom3Item : Component, IDoom3Activatable, IDoom3Saved
{
	static readonly ProfileScope ScopeTouch = new( "Doom3Item.Touch" );

	/// <summary>The mount whose sounds and ammo it uses, by its ident.</summary>
	[Property] public string Mount { get; set; }

	/// <summary>What it gives: its <c>inv_*</c> keys without the prefix (the entity's over its entityDef's), in order.</summary>
	[Property] public Dictionary<string, string> Gives { get; set; } = [];

	/// <summary>What a session's thing it is, if it's one.</summary>
	public enum SharedKind { None, Pda, Video, Carried }

	[Property] public SharedKind Shared { get; set; }

	/// <summary>The PDA's <c>pda_name</c> or the disk's <c>video</c>: the name of its decl.</summary>
	[Property] public string DeclName { get; set; }

	/// <summary>What it plays when it's taken (<c>snd_acquire</c>).</summary>
	[Property] public string Sound { get; set; }

	/// <summary>Its trigger about its origin, in the world's axes.</summary>
	[Property] public BBox Box { get; set; } = new( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 32 ) );

	/// <summary>Whether touching it takes it when the map starts (neither <c>triggerFirst</c> nor <c>no_touch</c>).</summary>
	[Property] public bool StartsTouchable { get; set; } = true;

	/// <summary><c>triggerFirst</c>: being activated lets it be touched.</summary>
	[Property] public bool TriggerFirst { get; set; }

	/// <summary>Its <c>inv_name</c> and <c>inv_icon</c>, for the HUD's pickup notice and, carried, the PDA's screen.</summary>
	[Property] public string InvName { get; set; }
	[Property] public string InvIcon { get; set; }

	/// <summary>A carried item's <c>inv_text</c> and <c>inv_id</c>, and whether it's a power cell (<c>inv_powercell</c>).</summary>
	[Property] public string InvText { get; set; }
	[Property] public string InvId { get; set; }
	[Property] public bool IsPowerCell { get; set; }

	/// <summary>
	/// Whether touching it takes it now (the game's canPickUp): <see cref="StartsTouchable"/> until it's been armed or loaded.
	/// Not taken in OnAwake, which runs before the map's properties are set on one added while the game runs.
	/// </summary>
	public bool CanPickUp
	{
		get => canPickUp ?? StartsTouchable;
		private set => canPickUp = value;
	}

	bool? canPickUp;

	/// <summary>A player has it. Its targets may lead back to it, which mustn't give it twice.</summary>
	bool taken;

	/// <summary>It's being activated by the player who gets it, whether or not touching takes it.</summary>
	bool activating;

	/// <summary>
	/// Whether a player who reaches it gets it now, on the host. Not while a save's map is being put back, which decides
	/// whether it's still there.
	/// </summary>
	internal bool CanBeTaken => !taken && (activating
		|| CanPickUp && Components.Get<Doom3Entity>() is not { IsHidden: true } && Doom3ScriptSystem.Get( Scene ) is not { IsHeld: true });

	string IDoom3Saved.StateName => "item";

	protected override void OnFixedUpdate()
	{
		if ( !Doom3EntitySync.IsAuthority || Gives.Count == 0 && Shared == SharedKind.None || !CanPickUp || Scene.IsEditor )
			return;
		using var _ = ScopeTouch.Start();
		if ( !CanBeTaken )
			return;
		var origin = WorldPosition;
		var box = new BBox( origin + Box.Mins, origin + Box.Maxs );
		foreach ( var player in Doom3Ammo.PlayersNow( Scene ) )
		{
			if ( !player.IsValid() )
				continue;
			var feet = player.WorldPosition;
			float r = player.BodyRadius;
			var body = new BBox( feet + new Vector3( -r, -r, 0 ), feet + new Vector3( r, r, player.CurrentHeight ) );
			if ( !box.Overlaps( body ) )
				continue;
			if ( Pickup( player ) )
				return;
		}
	}

	public void Activate( GameObject activator )
	{
		if ( taken || activating || !Doom3EntitySync.IsAuthority )
			return;
		if ( !CanPickUp && TriggerFirst )
		{
			CanPickUp = true;
			return;
		}
		if ( Doom3Vitals.PlayerOf( activator ) is not { } player )
			return;
		activating = true;
		try
		{
			if ( Components.Get<Doom3Weapon>() is { } weapon )
				player.GameObject.Components.GetInDescendantsOrSelf<BaseInventoryComponent>()?.PickupWorldItem( weapon );
			else if ( Components.Get<Doom3Ammo>() is { } ammo )
				ammo.Take( player );
			else
				Pickup( player );
		}
		finally
		{
			activating = false;
		}
	}

	/// <summary>Gives it to a player and takes it away if anything was given. On the host.</summary>
	bool Pickup( PlayerController player )
	{
		if ( Shared != SharedKind.None )
		{
			if ( player.GameObject.Components.GetInDescendantsOrSelf<IDamageable>() is { MaxHealth: > 0, Health: <= 0 } )
				return false;
			Share( player.GameObject );
		}
		else if ( !Give( player ) )
			return false;
		Doom3Ammo.PlayTaken( Mount, Sound ?? "", WorldPosition, player.Network.OwnerId );
		Taken( player.GameObject );
		return true;
	}

	/// <summary>One of the session's things, found by a player: into the store, and told on every player's HUD.</summary>
	void Share( GameObject player )
	{
		if ( Doom3Progression.Get( Scene ) is not { } store )
			return;
		switch ( Shared )
		{
			case SharedKind.Pda:
				Doom3Pda.Found( store, Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount, DeclName, InvName, player );
				break;
			case SharedKind.Video:
				// 0x1004ac80: none without a name; one that's there already is still told of (GiveVideo 0x10081870).
				if ( string.IsNullOrWhiteSpace( DeclName ) )
					break;
				store.GiveVideo( DeclName );
				Doom3Hud.BroadcastPickup( InvName ?? "", InvIcon ?? "" );
				Doom3Hud.BroadcastFound( "videoPickup" );
				break;
			case SharedKind.Carried:
				store.GiveItem( new Doom3Progression.CarriedItem( InvName ?? "", InvIcon ?? "", InvText ?? "", InvId ?? "", IsPowerCell ) );
				Doom3Hud.BroadcastCarried( InvName ?? "", InvIcon ?? "" );
				break;
		}
	}

	/// <summary>
	/// A player was given what it has: activates its targets and takes it out of the map. On the host. Not for a weapon the
	/// player keeps, which goes on as theirs (see <see cref="Doom3Weapon"/>).
	/// </summary>
	internal void Taken( GameObject player )
	{
		taken = true;
		var entity = Components.Get<Doom3Entity>();
		entity?.ActivateTargets( player );
		// Gone for scripts and every machine now (the game removes it 5 s on, hidden till then). A moveable one is the host's
		// network object, which goes for clients as it goes; the rest are map entities that clients remove by number.
		if ( entity is { Number: >= 0 } && this.IsValid() && !Doom3EntitySync.IsNetworked( GameObject ) )
			Doom3EntitySync.Get( Scene )?.Removed( entity );
		if ( this.IsValid() )
		{
			GameObject.Enabled = false;
			GameObject.Destroy();
		}
	}

	bool Give( PlayerController player )
	{
		var go = player.GameObject;
		if ( go.Components.GetInDescendantsOrSelf<IDamageable>() is not { MaxHealth: > 0 } damageable || damageable.Health <= 0 )
			return false;
		bool given = false, named = false;
		foreach ( var (key, value) in Gives )
		{
			switch ( PlayerItems.StatOf( key ) )
			{
				case PlayerItems.Stat.Health:
					if ( PlayerItems.GiveHealth( (int)damageable.Health, (int)damageable.MaxHealth, value ) is { } health )
					{
						damageable.Health = health;
						given = true;
					}
					break;
				case PlayerItems.Stat.Armor:
					if ( PlayerItems.GiveArmor( (int)damageable.Armour, (int)damageable.MaxArmour, value ) is { } armor )
					{
						damageable.Armour = armor;
						given = true;
					}
					break;
				case PlayerItems.Stat.Air:
					given |= Doom3Air.Get( Scene )?.Give( go, value ) == true;
					break;
				case PlayerItems.Stat.Ammo:
					given |= GiveAmmo( go, key, value, ref named );
					break;
			}
		}
		// On the HUD of the player it's gone to: its name, unless its ammo's names are there (GiveItem 0x10080ead).
		if ( given && !named )
			Doom3Hud.TellPickup( go, InvName, InvIcon );
		return given;
	}

	/// <summary>
	/// idInventory::Give for <c>ammo_*</c>: refused at the type's most, else the amount is added (0 too: still taken), capped, and
	/// for any but 0 the HUD names the ammo.
	/// </summary>
	bool GiveAmmo( GameObject player, string type, string value, ref bool named )
	{
		if ( Sandbox.Mounting.Directory.Get( Mount ) is not IdTech4Mount game || game.FindAmmo( type ) is not { } ammo
			|| player.Components.GetInDescendantsOrSelf<BaseInventoryComponent>() is not { } inventory )
			return false;
		if ( inventory.GetAmmo( ammo ) >= ammo.MaxReserve )
			return false;
		int amount = PlayerItems.Atoi( value );
		if ( amount > 0 )
		{
			Doom3Ammo.GiveAmmo( inventory, ammo, amount );
			Doom3Hud.TellPickup( player, ammo.Title, "" );
			named = true;
		}
		return true;
	}

	// Kept as whether it differs from how it spawned, so one a save has nothing of (no record, or a save from before this)
	// is as it spawned.
	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		bool armed = state.Value( "armed", CanPickUp != StartsTouchable );
		if ( state.IsReading )
			CanPickUp = armed ? !StartsTouchable : StartsTouchable;
	}
}
