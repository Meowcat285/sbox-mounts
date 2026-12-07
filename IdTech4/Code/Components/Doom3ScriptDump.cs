using IdTech4.Scripting;

namespace IdTech4;

/// <summary>The <c>doom3_script_dump</c> console command, which writes a mount's compiled scripts out as text.</summary>
static class Doom3ScriptDump
{
	const string Folder = "doom3_script_dump";

	[ConCmd( "doom3_script_dump", Help = "Write the compiled Doom 3 script bytecode as text into the data folder: doom3_script_dump [mount] [function name filter]. Without a mount, every mounted idTech 4 game's" )]
	static void Dump( string mount = null, string filter = null )
	{
		var mounts = Sandbox.Mounting.Directory.GetAll()
			.Select( x => Sandbox.Mounting.Directory.Get( x.Ident ) as IdTech4Mount )
			.Where( x => x is not null && (string.IsNullOrEmpty( mount ) || x.Ident.Equals( mount, StringComparison.OrdinalIgnoreCase )) )
			.ToList();
		if ( mounts.Count == 0 )
		{
			Log.Warning( string.IsNullOrEmpty( mount ) ? "doom3_script_dump: no idTech 4 game is mounted" : $"doom3_script_dump: no idTech 4 mount called '{mount}'" );
			return;
		}

		FileSystem.Data.CreateDirectory( Folder );
		foreach ( var game in mounts )
		{
			if ( game.Scripts is not { } program )
			{
				Log.Warning( $"doom3_script_dump: {game.Title}'s scripts aren't there or don't compile" );
				continue;
			}
			var text = ScriptDumper.Dump( program, path => game.Files.Has( path ) ? game.Files.ReadText( path ) : null, filter );
			var file = $"{Folder}/{game.Ident}{(string.IsNullOrEmpty( filter ) ? "" : $"_{Safe( filter )}")}.txt";
			FileSystem.Data.WriteAllText( file, text );
			Log.Info( $"doom3_script_dump: wrote {game.Title}'s scripts to {FileSystem.Data.GetFullPath( file )}" );
		}
	}

	static string Safe( string name ) => string.Concat( name.Select( c => char.IsLetterOrDigit( c ) || c is '_' or '-' ? c : '_' ) );
}
