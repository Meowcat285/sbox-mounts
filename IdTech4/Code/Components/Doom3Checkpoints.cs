using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace IdTech4;

/// <summary>
/// Checkpoints: the one save the original makes by itself. Written through Sandbox's own save system, as GoldSrc's mount
/// does, to <c>saves/doom3-autosave-&lt;map&gt;.sav</c> in the game's data, where Sandbox's save menu lists it under the
/// title the original gives it, and loaded by map with <c>doom3_load_checkpoint</c> or from that menu.
/// </summary>
/// <remarks>
/// <para>
/// When, in Doom3.exe (reading only, not run): the function that moves the session to a new map (0x455610) saves at its end
/// (0x452e00 with autosave set) under a name made at 0x450760, "^3AutoSave:^0" and the mapDef's <c>name</c>, unless the
/// <c>devmap</c> key is in the map's spawn data (0x455651 to 0x455672). The session's own <c>map</c> command, which the game
/// DLL sends for <c>target_endLevel</c>, deletes that key first (0x455ad2); a <c>devmap</c> key on the entity sends
/// <c>devmap</c>, which sets it. The console's <c>map</c> and <c>devmap</c> both start the map with it set (0x45669c,
/// 0x45682d, set at 0x455d4f), so neither saves. A new game from the main menu does (0x459ef9, with it clear); the mount has
/// no main menu, and a map loaded from Sandbox's menu is taken as the console's <c>map</c>.
/// </para>
/// <para>
/// What loads it: after a death in single player the game DLL sends <c>died</c> once attack is pressed 1.7 s after it
/// (<c>respawn_delay</c>) or 10 s after that anyway (base 0x10087215 to 0x1008723b, 0x1007be10, with <c>g_testDeath</c>
/// 0). The exe answers with the map unloaded and <c>guis/restart.gui</c> (0x455b93): "Restart" loads the autosave of the
/// map (0x459be8 to 0x459bfa) and starts the map anew if there's none (0x459c3f); the others load a save picked from a list,
/// or go to the main menu. Nothing is loaded without the player choosing it, so here nothing loads one on a death either.
/// </para>
/// <para>
/// Only for one player (GoldSrc's rule): every load sends every client through a loading screen, and each gets a new
/// player at a spawn point. With anyone else connected none is written or loaded, and nothing here runs.
/// </para>
/// </remarks>
public static class Doom3Checkpoints
{
	/// <summary>Whether a level change writes a checkpoint. Only the host's counts.</summary>
	[ConVar( "doom3_checkpoints", Help = "Whether a Doom 3 level change by target_endLevel saves a checkpoint of the next map once players are at its start, as the original's autosave does. Only with nobody else connected. The host's setting counts" )]
	public static bool Enabled { get; set; } = true;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeWrite = new( "Doom3Checkpoints.Write" );

	/// <summary>The host alone, not a dedicated server.</summary>
	static bool IsSolo => Networking.IsHost && Connection.All.Count <= 1 && !Application.IsDedicatedServer;

	/// <summary>
	/// Where a map's checkpoint is kept in the game's data, by the map's file name (no two maps of the two games share one):
	/// Sandbox's save menu lists every <c>saves/*.sav</c>.
	/// </summary>
	internal static string PathOf( string map ) => $"saves/doom3-autosave-{System.IO.Path.GetFileNameWithoutExtension( map ?? "" ).ToLowerInvariant()}.sav";

	/// <summary>
	/// The title the menu shows: the original's "AutoSave:" and the mapDef's <c>name</c> (0x450760, without its colour codes),
	/// or the map's file name if it has no mapDef.
	/// </summary>
	static string TitleOf( Doom3Entity world )
	{
		var game = world.Game;
		var decl = game?.Decls.Maps.GetValueOrDefault( world.MapName ?? "" );
		var name = decl is null ? null : game.Localize( game.Decls.ValueOf( decl, "name" ) );
		return $"AutoSave: {(string.IsNullOrWhiteSpace( name ) ? System.IO.Path.GetFileNameWithoutExtension( world.MapName ?? "" ) : name)}";
	}

	/// <summary>
	/// Sets a value the save keeps for the menu (<c>Title</c>, <c>Timestamp</c>), and gives back the one it replaced. Sandbox
	/// keeps them for the session and its menu sets both on every save of its own, so one left behind does no harm.
	/// </summary>
	static string SetMetadata( GameObjectSystem system, string key, string value )
	{
		var type = TypeLibrary.GetType( system.GetType() );
		var old = type.GetMethod( "GetMetadata" ).InvokeWithReturn<string>( system, [key, null] );
		type.GetMethod( "SetMetadata" ).Invoke( system, [key, value] );
		return old;
	}

	/// <summary>One of Sandbox's systems of the scene, found by its type name: a mount can't name the type.</summary>
	internal static GameObjectSystem SystemOf( Scene scene, string name )
	{
		GameObjectSystem system = null;
		var type = TypeLibrary.GetType( name );
		if ( type is null )
			return null;
		scene.RunEvent<ISceneLoadingEvents>( listener =>
		{
			if ( listener is GameObjectSystem candidate && TypeLibrary.GetType( candidate.GetType() ) == type )
				system = candidate;
		} );
		return system;
	}

	/// <summary>
	/// On the host, after a level change by <c>target_endLevel</c> once players are at the next map's start, between game
	/// frames: saves the checkpoint of that map.
	/// </summary>
	internal static void Write( Doom3Entity world )
	{
		if ( !Enabled || !IsSolo || !world.IsValid() || world.Scene is not { IsEditor: false } scene )
			return;
		using var _ = ScopeWrite.Start();
		var instance = world.Components.Get<MapInstance>( FindMode.EverythingInAncestors );
		var state = instance?.Components.Get<Doom3SaveState>( FindMode.EverythingInSelf );
		if ( state is null || state.HoldsMap || Doom3ScriptSystem.Get( scene ) is { InFrame: true } )
			return;
		var path = PathOf( instance.MapName );
		bool ok = false, logged = state.HasFailed;
		try
		{
			if ( SystemOf( scene, "Sandbox.SaveSystem" ) is { } system )
			{
				var title = SetMetadata( system, "Title", TitleOf( world ) );
				var time = SetMetadata( system, "Timestamp", DateTime.Now.ToString( "yyyy-MM-dd HH:mm:ss" ) );
				ok = TypeLibrary.GetType( system.GetType() ).GetMethod( "Save" ).InvokeWithReturn<bool>( system, [path] );
				if ( title is not null ) SetMetadata( system, "Title", title );
				if ( time is not null ) SetMetadata( system, "Timestamp", time );
				// The menu's picture of a save it overwrote would show somewhere else.
				var thumb = System.IO.Path.ChangeExtension( path, "thumb.png" );
				if ( ok && FileSystem.Data.FileExists( thumb ) )
					FileSystem.Data.DeleteFile( thumb );
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: can't save the checkpoint of {world.MapName}: {ex.Message}" );
			return;
		}
		if ( !ok )
			Log.Warning( $"Doom 3: Sandbox didn't save the checkpoint of {world.MapName}" );
		// A map part that failed has been told of already, unless an earlier save's failure keeps the state quiet.
		else if ( Doom3SaveState.SavesMap && !state.WroteMap && (logged || !state.HasFailed) )
			Log.Warning( $"Doom 3: the checkpoint of {world.MapName} has no place in the map, so loading it starts the map from its beginning" );
	}

	/// <summary>Loads the checkpoint of a map, or of the Doom 3 map that's loaded.</summary>
	[ConCmd( "doom3_load_checkpoint", Help = "Load the checkpoint of a Doom 3 map, saved when a level change arrived there: doom3_load_checkpoint [map], the map that's loaded if none is given. Only on the host, with nobody else connected" )]
	public static void LoadCheckpoint( string map = "" )
	{
		if ( Game.ActiveScene is not { IsEditor: false } scene )
			return;
		if ( !IsSolo )
		{
			Log.Warning( "Doom 3: checkpoints are only loaded by the host with nobody else connected" );
			return;
		}
		if ( string.IsNullOrWhiteSpace( map ) )
			map = scene.GetAllComponents<Doom3SaveState>().Select( x => x.Components.Get<MapInstance>( FindMode.EverythingInSelf )?.MapName ).FirstOrDefault( x => x is not null );
		if ( string.IsNullOrWhiteSpace( map ) )
		{
			Log.Warning( "Doom 3: no Doom 3 map is loaded; name the map whose checkpoint to load" );
			return;
		}
		var path = PathOf( map );
		if ( !FileSystem.Data.FileExists( path ) )
		{
			Log.Warning( $"Doom 3: there's no checkpoint of {System.IO.Path.GetFileNameWithoutExtension( map )}" );
			return;
		}
		// Read here first, so a spoilt file gives this one line rather than Sandbox's and another.
		try
		{
			if ( JsonNode.Parse( FileSystem.Data.ReadAllText( path ) ) is not JsonObject )
				throw new System.IO.InvalidDataException( "it isn't a save" );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: the checkpoint of {System.IO.Path.GetFileNameWithoutExtension( map )} can't be read: {ex.Message}" );
			return;
		}
		if ( SystemOf( scene, "Sandbox.SaveSystem" ) is not { } system )
		{
			Log.Warning( "Doom 3: there's no Sandbox save system here to load the checkpoint with" );
			return;
		}
		_ = Load( system, path );
	}

	static async Task Load( GameObjectSystem system, string path )
	{
		try
		{
			if ( !await TypeLibrary.GetType( system.GetType() ).GetMethod( "Load" ).InvokeWithReturn<Task<bool>>( system, [path] ) )
				Log.Warning( $"Doom 3: Sandbox didn't load the checkpoint {path}" );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: can't load the checkpoint {path}: {ex.Message}" );
		}
	}
}
