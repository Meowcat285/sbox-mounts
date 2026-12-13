namespace IdTech4;

/// <summary>
/// Doom 3: Resurrection of Evil, a mod over Doom 3: its <c>d3xp</c> folder sits in Doom 3's install (app 9070's manifest has
/// the install folder "Doom 3") and is loaded over <c>base</c>, its files replacing base's.
/// </summary>
public sealed class ResurrectionOfEvilMount : IdTech4Mount
{
	public override string Ident => "d3xp";
	public override string Title => "DOOM 3: Resurrection of Evil";
	protected override long AppId => 9070;
	protected override long InstallAppId => 9050;
	protected override IReadOnlyList<string> Folders => ["base", "d3xp"];

	/// <summary>
	/// d3xp/gamex86.dll compiles <c>script/doom_main.script</c> (base's, with d3xp's replaced files), then
	/// <c>script/&lt;fs_game_base&gt;_main.script</c> and <c>script/&lt;fs_game&gt;_main.script</c> if they're there
	/// (0x10042b3e, 0x100fcf96), defines carrying over. With fs_game d3xp and no fs_game_base that's <c>script/d3xp_main.script</c>.
	/// </summary>
	protected override IReadOnlyList<string> ScriptFiles => ["script/doom_main.script", "script/d3xp_main.script"];

	/// <summary>
	/// d3xp/gamex86.dll's inventory doesn't count the clip (idWeapon's ammo events 0x100B5060..0x100B51E0, launchProjectiles
	/// 0x100BA3B0, UpdateGUI 0x100B5F40; dhewm3 -game d3xp: the double-barrel's shot takes the clip from 2 to 0 and leaves
	/// 318 carried, its reload moves 2 from 318 to the clip).
	/// </summary>
	public override bool ClipApartFromInventory => true;
}
