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

	[Rpc.Host]
	static void HostSpawn( string mount, int id, string keyText, float weaponNow )
	{
		var scene = Sandbox.Game.ActiveScene;
		if ( scene is null || Sandbox.Mounting.Directory.Get( mount ) is not IdTech4Mount game )
			return;
		var keys = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var line in keyText.Split( '\n' ) )
		{
			int tab = line.IndexOf( '\t' );
			if ( tab > 0 )
				keys[line[..tab]] = line[(tab + 1)..];
		}
		if ( keys.TryGetValue( "shaderParm4", out var offset ) )
			keys["shaderParm4"] = ToGameClock( scene, offset, weaponNow );
		using ( scene.Push() )
		{
			if ( Doom3Spawner.Get( scene )?.SpawnKeys( null, keys, game ) is { } entity )
				spawnedFor[(Rpc.Caller?.Id ?? Guid.Empty, id)] = entity;
		}
	}

	[Rpc.Host]
	static void HostSpawnedEvent( int id, string what, string value, float weaponNow )
	{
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
				entity.GameObject.WorldPosition = Doom3EntityEvents.Vector( value );
				break;
			default:
				if ( what.StartsWith( "shaderParm", StringComparison.Ordinal ) && int.TryParse( what["shaderParm".Length..], out int parm ) && entity.Components.Get<Doom3ShaderParms>() is { } parms )
				{
					var text = parm == 4 ? ToGameClock( entity.Scene, value, weaponNow ) : value;
					if ( float.TryParse( text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float number ) )
						parms.SetParm( parm, number );
				}
				break;
		}
	}
}
