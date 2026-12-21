namespace IdTech4;

/// <summary>
/// A <c>func_radiochatter</c> (idFuncRadioChatter, base gamex86.dll; d3xp 0x1005e320 is the same). Activated (0x10054dd0),
/// with the activator if it's a player, else the local player:
/// <list type="number">
/// <item><c>radioChatterUp</c> on the HUD.</item>
/// <item>With <c>snd_radiochatter</c> set, that shader (made from a file name if it isn't declared) starts on the
/// player's radio channel (11, flags 8, not broadcast), and <c>time</c> becomes its length in milliseconds plus 150, in
/// seconds, which it keeps from then on.</item>
/// <item><c>&lt;resetradiohud&gt;</c> is posted for <c>time</c> seconds (Spawn 0x10054d80: default "5.0") with the player.
/// It raises <c>radioChatterDown</c> and activates the entity's targets with the player (0x10054ea0).</item>
/// </list>
/// The host does it and every machine's HUD shows it, the same file heard by each as their own radio (a map event, so for
/// every player: <see cref="Doom3Hud"/>).
/// </summary>
[Title( "Doom 3 Radio Chatter" ), Category( "Doom 3" ), Icon( "radio" )]
public sealed class Doom3RadioChatter : Component, IDoom3Activatable
{
	/// <summary>The posted event that ends it (the game's name).</summary>
	public const string ResetRadioHud = "<resetradiohud>";

	Doom3Entity Entity => Components.Get<Doom3Entity>();

	/// <summary>The chatter's files, loaded on every machine as the map starts: a file's first play otherwise started about 1 s late (alphalabs1's tim_func_radiochatter_6), after the window's time was counted.</summary>
	readonly List<SoundFile> loaded = [];

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer || Entity is not { Game: { } game } entity )
			return;
		if ( Doom3EntityEvents.Value( entity, "snd_radiochatter" ) is { Length: > 0 } shader && game.FindSoundShader( shader ) is { } decl )
			foreach ( var file in decl.Files.Concat( decl.Leadins.Where( x => x is not null ) ) )
				if ( game.SoundFileFor( file, false ) is { } sound )
					loaded.Add( sound );
	}

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || Entity is not { } entity || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		var player = Doom3Entity.PlayerOf( activator )?.GameObject ?? scripts.LocalPlayer;
		float seconds = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "time" ) ?? "5.0", false );
		var shader = Doom3EntityEvents.Value( entity, "snd_radiochatter" ) ?? "";
		var file = "";
		if ( shader.Length > 0 && entity.Game is { } game && game.FindSoundShader( shader ) is { Files.Count: > 0 } decl )
		{
			// The file as the emitter picks it: the shader's count times a random fraction.
			int choice = Math.Clamp( (int)(decl.Files.Count * Random.Shared.NextSingle()), 0, decl.Files.Count - 1 );
			file = choice < decl.Leadins.Count && decl.Leadins[choice] is { } leadin ? leadin : decl.Files[choice];
			seconds = (game.SoundLength( file ) + 150) * 0.001f;
			Doom3EntitySync.SetKey( entity, "time", seconds.ToString( "R", System.Globalization.CultureInfo.InvariantCulture ) );
		}
		Doom3Hud.BroadcastRadio( true, entity.Mount ?? "", shader, file );
		scripts.Post( this, seconds, ResetRadioHud, player );
	}

	/// <summary>ResetRadioHud: the HUD's radio goes, and the targets are activated with the player.</summary>
	internal void Reset( GameObject player )
	{
		Doom3Hud.BroadcastRadio( false, "", "", "" );
		Entity?.ActivateTargets( player );
	}
}
