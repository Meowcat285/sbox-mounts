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

	/// <summary>
	/// Ammo is shared with Doom 3 by name: Doom 3's shells feed the double-barrel, its bullets the RoE machinegun. The game
	/// keeps one count per ammo name for a player, whatever weapon uses it (each weapon def's <c>ammoType</c> names it; RoE's
	/// double-barrel and shotgun both name <c>ammo_shells</c>), and RoE's player def gives the same <c>max_ammo_</c> limits as
	/// base's for every name base has (shells 320, bullets 360, rockets 96, cells 500, grenades 50, souls 5, bfg 32, clip and
	/// belt 600), adding only <c>ammo_bloodstone</c>. So every name Doom 3 has is Doom 3's resource, and the two mounts' weapons
	/// draw on one pool; only when Doom 3 isn't mounted are this mount's own used.
	/// </summary>
	/// <remarks>
	/// The engine reads a mount that's on only when something of it is first asked for, so Doom 3 may not have been read when
	/// a weapon of this one is made: looking its ammo up by path has it read then.
	/// </remarks>
	protected override BaseAmmoResource SharedAmmo( string type ) =>
		Sandbox.Mounting.Directory.Get( "doom3" ) is IdTech4Mount { IsMounted: true } doom3 && doom3 != this
			&& doom3.GetByPath( $"mount://{doom3.Ident}/{AmmoPath( type )}" ) is not null ? doom3.FindAmmo( type ) : null;

	/// <summary>A tie of slots with a Doom 3 weapon goes to the Doom 3 one (see <see cref="IdTech4Mount.SlotOrderTieBreak"/>).</summary>
	internal override int SlotOrderTieBreak => 1;
}
