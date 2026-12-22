namespace IdTech4;

/// <summary>
/// An item that gives nothing but ammo (an idItem with an <c>inv_ammo_</c> key), taken by a player who touches it while
/// they can carry more of that ammo. Not a <see cref="BaseInventoryItem"/>, as Sandbox's inventory takes nothing but
/// weapons from the world.
/// </summary>
/// <remarks>
/// Checked in the game (dhewm3): an item is taken when only part of it fits, filling up to the cap, and is left at the
/// cap; one that a player stands on is taken as soon as they drop below the cap, so touching is checked every fixed
/// update rather than only when a player arrives.
/// </remarks>
[Title( "Doom 3 Ammo" ), Category( "Doom 3" ), Icon( "workspaces" )]
public sealed class Doom3Ammo : Component
{
	/// <summary>The mount that it's from.</summary>
	[Property, Group( "Doom 3" )] public string Mount { get; set; } = "doom3";

	[Property] public BaseAmmoResource AmmoType { get; set; }

	[Property] public int Amount { get; set; }

	/// <summary>What it plays when it's taken (<c>snd_acquire</c>): a sound shader or a sound file.</summary>
	[Property] public string Sound { get; set; }

	protected override void OnFixedUpdate()
	{
		// Only the machine that runs the map gives it: clients' copies of one that's bound to another entity give nothing.
		if ( !Doom3EntitySync.IsAuthority || AmmoType is null || Amount <= 0 )
			return;
		// A map's may have to be activated first (Doom3Item).
		if ( Components.Get<Doom3Item>() is { CanBeTaken: false } )
			return;
		var box = Components.Get<BoxCollider>();
		var bounds = box is null ? BBox.FromPositionAndSize( WorldPosition ) : BBox.FromPositionAndSize( box.Center, box.Scale ).Transform( WorldTransform );
		foreach ( var player in PlayersNow( Scene ) )
		{
			if ( !player.IsValid() )
				continue;
			// As close as the inventory reaches for weapons (its touch pickup).
			var inventory = player.GameObject.Components.GetInDescendantsOrSelf<BaseInventoryComponent>();
			if ( !inventory.IsValid() || bounds.ClosestPoint( inventory.WorldPosition ).Distance( inventory.WorldPosition ) > inventory.PickupRadius )
				continue;
			if ( Take( player ) )
				return;
		}
	}

	/// <summary>Gives it to a player, and it's gone, unless they can't carry more of that ammo. On the host.</summary>
	internal bool Take( PlayerController player )
	{
		var inventory = player.GameObject.Components.GetInDescendantsOrSelf<BaseInventoryComponent>();
		if ( !inventory.IsValid() || AmmoType is null || inventory.GetAmmo( AmmoType ) >= AmmoType.MaxReserve || GiveAmmo( inventory, AmmoType, Amount ) <= 0 )
			return false;
		PlayTaken( Mount, Sound ?? "", WorldPosition, player.Network.OwnerId );
		if ( Components.Get<Doom3Item>() is { } item )
		{
			Doom3Hud.TellPickup( player.GameObject, AmmoType.Title, "" );
			item.Taken( player.GameObject );
		}
		else
			GameObject.Destroy();
		return true;
	}

	/// <summary>
	/// Gives ammo through the game's own inventory type when it declares a <c>GiveAmmo( BaseAmmoResource, int )</c> of its
	/// own: Sandbox's PlayerInventory hides the base one with <c>new</c> to show its pickup notice (sbox-public
	/// game/addons/sandbox/Code/Player/PlayerInventory.Pickups.cs), and a call through BaseInventoryComponent would skip it.
	/// The mount can't name the game's type, so it's found through the type library, once per type.
	/// </summary>
	internal static int GiveAmmo( BaseInventoryComponent inventory, BaseAmmoResource type, int amount )
	{
		var kind = inventory.GetType();
		if ( !gameGiveAmmo.TryGetValue( kind, out var method ) )
		{
			method = null;
			for ( var t = kind; t is not null && t != typeof( BaseInventoryComponent ); t = t.BaseType )
			{
				method = TypeLibrary.GetType( t )?.Methods.FirstOrDefault( x => x.Name == "GiveAmmo" && !x.IsStatic
					&& x.DeclaringType?.TargetType == t && x.ReturnType == typeof( int ) && x.Parameters.Length == 2
					&& x.Parameters[0].ParameterType == typeof( BaseAmmoResource ) && x.Parameters[1].ParameterType == typeof( int ) );
				if ( method is not null )
					break;
			}
			gameGiveAmmo[kind] = method;
		}
		return method is not null ? method.InvokeWithReturn<int>( inventory, [type, amount] ) : inventory.GiveAmmo( type, amount );
	}

	static readonly Dictionary<Type, MethodDescription> gameGiveAmmo = [];

	/// <summary>
	/// The scene's players who have arrived in the map (<see cref="Doom3LevelChange.IsComing"/>), looked up once per fixed
	/// update for every ammo item (each item asking the scene itself makes a query object per item per tick: ~0.2 MiB per
	/// 2 s idle on Alpha Labs 1).
	/// </summary>
	internal static List<PlayerController> PlayersNow( Scene scene )
	{
		if ( playersScene != scene || playersAt != Time.Now )
		{
			playersScene = scene;
			playersAt = Time.Now;
			players.Clear();
			players.AddRange( scene.GetAllComponents<PlayerController>().Where( x => !Doom3LevelChange.IsComing( x ) ) );
		}
		return players;
	}

	static readonly List<PlayerController> players = [];
	static Scene playersScene;
	static float playersAt = float.NaN;

	/// <summary>The sound of a pickup, for everyone. By value, as a bound item is a different object on each machine.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void PlayTaken( string mount, string sound, Vector3 position, Guid taker )
	{
		if ( Application.IsDedicatedServer || sound.Length == 0 || Sandbox.Mounting.Directory.Get( mount ) is not IdTech4Mount game )
			return;
		var handle = game.FindSound( sound ) is { } shader ? Sandbox.Sound.Play( shader, position )
			: game.FindSoundFile( sound, false ) is { } file ? Sandbox.Sound.PlayFile( file ) : null;
		if ( !handle.IsValid() )
			return;
		handle.Position = position;
		handle.DopplerScale = 0;
		// The one who took it hears it as their own.
		if ( Connection.Local is null || Connection.Local.Id == taker )
			handle.SpacialBlend = 0;
	}
}
