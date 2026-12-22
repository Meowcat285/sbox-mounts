using IdTech4.Formats;
using IdTech4.Scripting;
using IdTech4.Weapons;

namespace IdTech4;

/// <summary>
/// <c>sys.spawn</c> from a weapon's script: the BFG's overcharge explosion (<c>env_bfg_overcharge</c>) and the hand grenade's
/// explosion in the hand (<c>env_grenade_explodeinhand</c>), both idAnimatedEntity with a particle system as their model,
/// which the script then places (<c>setOrigin</c>), starts (<c>setShaderParm( SHADERPARM_TIMEOFFSET, -sys.getTime() )</c>)
/// and removes 2 s on (doom_util's <c>delayRemove</c>).
/// </summary>
/// <remarks>
/// The script runs on the weapon's owner, but entities are the host's (<see cref="Doom3Spawner"/>): the script gets a
/// stand-in (<see cref="SpawnedStandIn"/>) that keeps what's set on it until the end of the weapon's frame, when the host is
/// asked to make the entity from the spawn args with its origin and shader parms among them (the game sets both in the same
/// frame it spawns, before anything draws). The host builds it as any entity made at run time, and clients build theirs
/// from its record (<see cref="Doom3EntitySync"/>), late joiners too. What's done to it later (another origin or parm, its
/// removal) is sent on. Parm 4 is a time on the owner's weapon clock: the host turns it into the same offset from now on
/// the game clock its particles are drawn by.
/// </remarks>
public sealed partial class Doom3Weapon
{
	/// <summary>Stand-ins made this weapon frame, to send to the host at its end.</summary>
	readonly List<SpawnedStandIn> spawnsToSend = [];

	static int nextSpawnId;

	/// <summary>On the host: what was made for whom, by the caller's connection and the stand-in's number.</summary>
	static readonly Dictionary<(Guid Caller, int Id), Doom3Entity> spawnedFor = [];

	static int spawnedForSweepAt = 64;

	/// <summary>What a weapon's script holds of an entity it spawned.</summary>
	sealed class SpawnedStandIn : IScriptEventHandler
	{
		public int Id;
		public string Mount;
		public Dictionary<string, string> Keys;
		public Vector3 Origin;
		public bool HasOrigin;
		public readonly Dictionary<int, float> Parms = [];
		public int SetAtMs;
		public bool Sent, Removed;
		public Doom3Weapon Weapon;

		public string Kind => "idAnimatedEntity";

		public bool TryCall( ref ScriptCall c )
		{
			switch ( c.Name )
			{
				case "setOrigin":
				case "setWorldOrigin":
					Origin = c.Vector( 0 );
					HasOrigin = true;
					if ( Sent )
						HostSpawnedEvent( Id, "origin", Format( Origin ), 0 );
					return true;
				case "getOrigin":
				case "getWorldOrigin":
					c.Return( Origin );
					return true;
				case "setShaderParm":
				{
					int parm = (int)c.Float( 0 );
					float value = c.Float( 1 );
					Parms[parm] = value;
					SetAtMs = Weapon.IsValid() ? Weapon.script?.Time ?? 0 : 0;
					if ( Sent )
						HostSpawnedEvent( Id, $"shaderParm{parm}", value.ToString( System.Globalization.CultureInfo.InvariantCulture ), SetAtMs / 1000f );
					return true;
				}
				case "remove":
					if ( !Removed )
					{
						Removed = true;
						if ( Sent )
							HostSpawnedEvent( Id, "remove", "", 0 );
					}
					return true;
			}
			return false;
		}
	}

	static string Format( Vector3 v ) => FormattableString.Invariant( $"{v.x} {v.y} {v.z}" );

	IScriptEventHandler IWeaponWorld.Spawn( Dictionary<string, string> args )
	{
		if ( Game is not { } mount )
			return null;
		var className = args.GetValueOrDefault( "classname" ) ?? "";
		if ( mount.Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is null )
		{
			// idGameLocal::SpawnEntityDef (0x10038108)
			((IWeaponWorld)this).Warn( $"Unknown classname '{className}'." );
			return null;
		}
		var standIn = new SpawnedStandIn { Id = ++nextSpawnId, Mount = mount.Ident, Keys = args, Weapon = this };
		spawnsToSend.Add( standIn );
		return standIn;
	}

	/// <summary>The end of a weapon frame: what its script spawned this frame goes to the host, with what was set on it.</summary>
	void SendSpawns( int timeMs )
	{
		if ( spawnsToSend.Count == 0 )
			return;
		foreach ( var standIn in spawnsToSend )
		{
			standIn.Sent = true;
			if ( standIn.Removed )
				continue;
			var keys = new Dictionary<string, string>( standIn.Keys, StringComparer.OrdinalIgnoreCase );
			if ( standIn.HasOrigin )
				keys["origin"] = Format( standIn.Origin );
			foreach ( var (parm, value) in standIn.Parms )
				keys[$"shaderParm{parm}"] = value.ToString( System.Globalization.CultureInfo.InvariantCulture );
			var text = string.Join( "\n", keys.Select( x => $"{x.Key}\t{x.Value}" ) );
			HostSpawn( standIn.Mount, standIn.Id, text, (standIn.Parms.Count > 0 ? standIn.SetAtMs : timeMs) / 1000f );
		}
		spawnsToSend.Clear();
	}

	/// <summary>Parm 4, a time on the owner's weapon clock (seconds), as the same offset from now on this scene's game clock.</summary>
	static string ToGameClock( Scene scene, string value, float weaponNow )
	{
		if ( !float.TryParse( value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parm ) )
			return value;
		float now = (Doom3ScriptSystem.Get( scene )?.EventTime ?? 0) / 1000f;
		return (parm + weaponNow - now).ToString( System.Globalization.CultureInfo.InvariantCulture );
	}

	/// <summary>
	/// On the host: a client's weapon script spawned something. A static RPC takes any caller, so from a client it's taken
	/// only for an entityDef that a weapon of theirs names by a <c>def_</c> key (the scripts spawn <c>getKey( "def_overcharge" )</c>
	/// and <c>getKey( "def_explode_inhand" )</c>, weapon_bfg.script and weapon_handgrenade.script), held now or when they
	/// died moments ago (the grenade in the hand kills its holder before this arrives), placed near that holder's eye, and
	/// with no keys but its class, origin and shader parms (what <see cref="SendSpawns"/> sends). Both are idAnimatedEntity,
	/// which the item it drops (<c>def_dropItem</c>) isn't.
	/// </summary>
	[Rpc.Host]
	static void HostSpawn( string mount, int id, string keyText, float weaponNow )
	{
		var scene = Sandbox.Game.ActiveScene;
		if ( scene is null || keyText is null || !float.IsFinite( weaponNow ) || Sandbox.Mounting.Directory.Get( mount ?? "" ) is not IdTech4Mount game )
			return;
		var keys = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var line in keyText.Split( '\n' ) )
		{
			int tab = line.IndexOf( '\t' );
			if ( tab > 0 )
				keys[line[..tab]] = line[(tab + 1)..];
		}
		var caller = Rpc.Caller;
		if ( caller is not null && !caller.IsHost && !MaySpawn( scene, game, caller, keys ) )
		{
			Log.Warning( $"Doom 3: refused a spawn of {keys.GetValueOrDefault( "classname" )} from {caller.DisplayName}: no weapon of theirs spawns it there" );
			return;
		}
		if ( keys.TryGetValue( "shaderParm4", out var offset ) )
			keys["shaderParm4"] = ToGameClock( scene, offset, weaponNow );
		using ( scene.Push() )
		{
			if ( Doom3Spawner.Get( scene )?.SpawnKeys( null, keys, game ) is { } entity )
			{
				PruneSpawnedFor();
				// The caller read at the start: building the entity calls RPCs, and calling one sets Rpc.Caller to this
				// machine without putting it back (Rpc.PreCall in sbox-public), so a client's spawn would be filed under the host.
				spawnedFor[(caller?.Id ?? Guid.Empty, id)] = entity;
			}
		}
	}

	/// <summary>
	/// Drops the entries of entities that are gone. Otherwise only a script's own <c>remove</c> takes them out, and what's
	/// removed another way (an explosion that ends itself, a new map, the caller leaving) would stay for the session. Swept
	/// when the table has doubled since the last sweep, so it costs little per spawn.
	/// </summary>
	static void PruneSpawnedFor()
	{
		if ( spawnedFor.Count < spawnedForSweepAt )
			return;
		foreach ( var (key, entity) in spawnedFor.ToArray() )
			if ( !entity.IsValid() )
				spawnedFor.Remove( key );
		spawnedForSweepAt = Math.Max( 64, spawnedFor.Count * 2 );
	}

	/// <summary>Whether a client's spawn request is one its weapon's script could make (see <see cref="HostSpawn"/>).</summary>
	static bool MaySpawn( Scene scene, IdTech4Mount game, Connection caller, Dictionary<string, string> keys )
	{
		var className = keys.GetValueOrDefault( "classname" );
		if ( string.IsNullOrWhiteSpace( className ) || !keys.TryGetValue( "origin", out var originText ) )
			return false;
		if ( game.Decls.Entities.GetValueOrDefault( className.Trim().ToLowerInvariant() ) is not { } entity
			|| !string.Equals( game.Decls.ValueOf( entity, "spawnclass" )?.Trim(), "idAnimatedEntity", StringComparison.OrdinalIgnoreCase ) )
			return false;
		foreach ( var (key, value) in keys )
			if ( !key.Equals( "classname", StringComparison.OrdinalIgnoreCase ) && !key.Equals( "origin", StringComparison.OrdinalIgnoreCase )
				&& !(key.StartsWith( "shaderParm", StringComparison.OrdinalIgnoreCase ) && TryFinite( value, out _ )) )
				return false;
		var origin = Doom3EntityEvents.Vector( originText );
		if ( origin.IsNaN || origin.IsInfinity )
			return false;
		foreach ( var weapon in scene.GetAllComponents<Doom3Weapon>() )
		{
			if ( weapon.Network.Owner?.Id == caller.Id && weapon.Holder is PlayerController holder
				&& string.Equals( weapon.Mount, game.Ident, StringComparison.OrdinalIgnoreCase )
				&& NamesDef( game, weapon.Definition, className ) && origin.Distance( holder.EyeTransform.Position ) <= RequestReach )
				return true;
		}
		return GrantFor( caller, game.Ident ) is { } grant && NamesDef( game, grant.Weapon, className ) && origin.Distance( grant.Eye ) <= RequestReach;
	}

	static bool TryFinite( string text, out float number ) =>
		float.TryParse( text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number ) && float.IsFinite( number );

	/// <summary>Whether a weapon's entityDef names another by one of its <c>def_</c> keys (its own or inherited).</summary>
	static bool NamesDef( IdTech4Mount game, string weaponDef, string name )
	{
		if ( weaponDef is null || name is null || game.Decls.Entities.GetValueOrDefault( weaponDef.ToLowerInvariant() ) is not { } entity )
			return false;
		foreach ( var value in WeaponDecls.WithPrefix( game.Decls, entity, "def_" ).Values )
			if ( string.Equals( value?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase ) )
				return true;
		return false;
	}

	/// <summary>
	/// A later change to what a client's weapon spawned (its origin, a parm, its removal). Only ever reaches entities spawned for
	/// the same caller (<see cref="spawnedFor"/> is keyed by the caller's connection), which <see cref="HostSpawn"/> checked.
	/// </summary>
	[Rpc.Host]
	static void HostSpawnedEvent( int id, string what, string value, float weaponNow )
	{
		if ( what is null || !float.IsFinite( weaponNow ) )
			return;
		var key = (Rpc.Caller?.Id ?? Guid.Empty, id);
		if ( !spawnedFor.TryGetValue( key, out var entity ) || !entity.IsValid() )
		{
			spawnedFor.Remove( key );
			return;
		}
		switch ( what )
		{
			case "remove":
				spawnedFor.Remove( key );
				entity.Remove();
				break;
			case "origin":
				// Not sent to clients by the sync system: no weapon script moves what it spawned after its first frame.
				if ( Doom3EntityEvents.Vector( value ) is { IsFinite: true } origin )
					entity.GameObject.WorldPosition = origin;
				break;
			default:
				if ( what.StartsWith( "shaderParm", StringComparison.Ordinal ) && int.TryParse( what["shaderParm".Length..], out int parm ) && entity.Components.Get<Doom3ShaderParms>() is { } parms )
				{
					var text = parm == 4 ? ToGameClock( entity.Scene, value, weaponNow ) : value;
					if ( TryFinite( text, out float number ) )
						parms.SetParm( parm, number );
				}
				break;
		}
	}
}
