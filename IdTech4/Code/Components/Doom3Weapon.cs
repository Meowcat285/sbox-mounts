using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// A weapon of Doom 3 (an entityDef with <c>weapon_scriptobject</c>), run the way its script runs it. Its timings are
/// the <c>#define</c>s of its script, and the rest comes from its entityDef: the projectile, damage, ammo and clip, the
/// models and the sounds, including those on its view model's animation frames.
/// </summary>
/// <remarks>
/// Each script's states are written out in <c>Doom3Weapon.Scripts.cs</c>, from the game's own script files. What the
/// game does in its code is either taken from what it shows (see the notes there) or an assumption.
/// </remarks>
[Title( "Doom 3 Weapon" ), Category( "Doom 3" ), Icon( "sports_martial_arts" )]
public sealed partial class Doom3Weapon : BaseCombatWeapon
{
	/// <summary>What the game multiplies every light by (<c>r_lightScale</c>), as the maps' lights are.</summary>
	const float LightScale = 2;

	/// <summary>How long the light of a shot lasts, when the weapon doesn't say (gamex86.dll).</summary>
	const float DefaultFlashTime = 0.25f;

	/// <summary>The impulse of a melee hit whose damage gives no push. Not taken from the game.</summary>
	const float BulletForce = 1500;

	/// <summary>The mount that it's from.</summary>
	[Property, Group( "Doom 3" )] public string Mount { get; set; } = "doom3";

	/// <summary>Its entityDef, such as <c>weapon_pistol</c>.</summary>
	[Property, Group( "Doom 3" )] public string Definition { get; set; }

	/// <summary>How it's turned in a holder's hand, from the way that its model faces.</summary>
	[Property, Group( "Doom 3" )] public Angles WorldModelAngles { get; set; } = new( 0, 0, 0 );

	internal IdTech4Mount Game => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;
	internal WeaponDescription Weapon => Game?.FindWeapon( Definition );

	/// <summary>How its script's names start, such as <c>PISTOL</c>.</summary>
	string Prefix => (Weapon?.ScriptObject ?? "").Replace( "weapon_", "" ).ToUpperInvariant();

	/// <summary>A number that its script defines, by what's after its prefix, such as <c>FIRERATE</c>.</summary>
	float Define( string name, float fallback ) => Weapon?.Defines?.Get( $"{Prefix}_{name}", fallback ) ?? fallback;

	/// <summary>Set it up as the game has it, for its prefab.</summary>
	internal void Configure( IdTech4Mount mount, WeaponDescription weapon )
	{
		Mount = mount.Ident;
		Definition = weapon.Name;
		DisplayName = weapon.Title;
		PreferredSlot = weapon.Slot;
		Value = Math.Max( weapon.Slot, 0 );
		DeployTime = 0;

		var ammo = mount.FindAmmo( weapon.AmmoType );
		UsesAmmo = ammo is not null && weapon.AmmoRequired > 0;
		UsesClips = UsesAmmo && weapon.ClipSize > 0;
		ClipMaxSize = Math.Max( weapon.ClipSize, 0 );
		PrimaryAmmoType = UsesAmmo ? ammo : null;
		StartingAmmo = UsesAmmo ? weapon.StartingAmmo : 0;
		AutoReload = true;
		CanCancelReload = false;

		HoldType = HoldTypes.GetValueOrDefault( weapon.ScriptObject ?? "", WeaponHolds.Pistol );
		Handedness = HoldType == WeaponHolds.Pistol ? WeaponHandedness.Right : WeaponHandedness.Both;

		// For NPCs, which pull the trigger themselves.
		float rate = Define( "FIRERATE", 0 ) is > 0 and var r ? r : Define( "FIREDELAY", 0 ) is > 0 and var d ? d : 0.5f;
		if ( Define( "FIRE_SKIPFRAMES", 0 ) is > 0 and var skip )
			rate = skip / (weapon.Defines?.Get( "GAME_FPS", 60 ) ?? 60);
		PrimaryDelay = rate;
		PrimaryAutomatic = true;
		var projectile = weapon.Projectile;
		Ballistics = Ballistics with
		{
			Damage = weapon.Melee?.Damage ?? projectile?.Damage?.Damage ?? 0,
			Range = weapon.Melee is not null ? weapon.MeleeDistance : projectile?.IsBullet == true ? projectile.Range : 2048,
			Pellets = (int)Math.Max( 1, Define( "NUMPROJECTILES", 1 ) ),
			Radius = 0,
		};
		Npc = Npc with { MaxRange = weapon.Melee is not null ? weapon.MeleeDistance : Npc.MaxRange };
		UsableByNpcs = weapon.ScriptObject is not ("weapon_flashlight" or "weapon_handgrenade" or "weapon_bfg");
	}

	/// <summary>How the engine's bodies hold each of them.</summary>
	static readonly Dictionary<string, string> HoldTypes = new( StringComparer.OrdinalIgnoreCase )
	{
		["weapon_fists"] = WeaponHolds.Fists,
		["weapon_flashlight"] = WeaponHolds.Melee,
		["weapon_chainsaw"] = WeaponHolds.MeleeTwoHanded,
		["weapon_pistol"] = WeaponHolds.Pistol,
		["weapon_shotgun"] = WeaponHolds.Shotgun,
		["weapon_machinegun"] = WeaponHolds.Smg,
		["weapon_chaingun"] = WeaponHolds.Rifle,
		["weapon_handgrenade"] = WeaponHolds.Throwable,
		["weapon_plasmagun"] = WeaponHolds.Rifle,
		["weapon_rocketlauncher"] = WeaponHolds.Shoulder,
		["weapon_bfg"] = WeaponHolds.Rifle,
	};

	#region Ammo

	/// <summary>
	/// The game counts what's in the clip as part of what's carried, and loads the clip out of that. Here what's carried
	/// is apart from the clip, so the two are added up.
	/// </summary>
	int AmmoAvailable() => !UsesAmmo ? 0 : (UsesPrimaryClip ? Math.Max( Clip1, 0 ) : 0) + Math.Min( Ammo1, int.MaxValue / 2 );

	/// <summary>Weapons without clips have everything that's carried "in the clip".</summary>
	int AmmoInClip() => !UsesAmmo ? 0 : UsesPrimaryClip ? Math.Max( Clip1, 0 ) : Ammo1;

	int ClipSize() => Weapon?.ClipSize ?? 0;

	/// <summary>
	/// What comes with it goes to what's carried, as in the game, and it comes loaded out of that. Whether the game loads a
	/// new weapon wasn't checked.
	/// </summary>
	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		// The base seeds what's carried only when there's none of it yet, and fills the clip from nothing.
		bool isNew = UsesPrimaryClip && Clip1 < 0;
		if ( isNew )
			Clip1 = 0;
		int given = UsesAmmo ? StartingAmmo : 0;
		StartingAmmo = 0;
		base.OnAdded( inventory );
		if ( given > 0 && PrimaryAmmoType is not null )
			inventory.GiveAmmo( PrimaryAmmoType, given );
		if ( isNew )
			Clip1 += TakeReserveAmmo( PrimaryAmmoType, Math.Min( ClipMaxSize, Ammo1 ) );
	}

	/// <summary>Picking up one that's carried already gives what ammo it comes with, as the game does.</summary>
	protected override bool OnAdding( BaseInventoryComponent inventory )
	{
		var existing = inventory.GetComponentsInChildren<Doom3Weapon>( true ).FirstOrDefault( x => x != this && x.Definition == Definition && x.Inventory == inventory );
		if ( existing is null )
		{
			if ( !base.OnAdding( inventory ) )
				return false;
			LeaveMap( true );
			return true;
		}
		if ( existing.UsesAmmo && existing.PrimaryAmmoType is not null && StartingAmmo > 0 && inventory.GiveAmmo( existing.PrimaryAmmoType, StartingAmmo ) > 0 )
		{
			LeaveMap( false );
			GameObject.Destroy();
		}
		return false;
	}

	/// <summary>
	/// Taken on the host. One that the map bound to another entity is a local copy on every machine (see
	/// <c>MapBuilder</c>): clients remove theirs, and the host's, if it's kept, becomes a network object, as what's in an
	/// inventory has to be. It's no longer a map entity anywhere.
	/// </summary>
	void LeaveMap( bool kept )
	{
		if ( Components.Get<Doom3Entity>() is not { Number: >= 0 } entity || Doom3EntitySync.IsNetworked( GameObject ) )
			return;
		Doom3EntitySync.Get( Scene )?.Removed( entity );
		entity.Destroy();
		if ( !kept )
			return;
		GameObject.SetParent( null, true );
		if ( GetComponent<Rigidbody>( true ) is { } body )
			body.MotionEnabled = true;
		GameObject.NetworkMode = NetworkMode.Object;
		GameObject.NetworkSpawn();
	}

	/// <summary>Move up to so much of what's carried into the clip (<c>addToClip</c>).</summary>
	void AddToClip( int amount )
	{
		if ( !UsesPrimaryClip )
			return;
		if ( !Networking.IsHost )
		{
			HostAddToClip( amount );
			// What the host will do, so the script sees it now.
			Clip1 += Math.Max( 0, Math.Min( Math.Min( amount, ClipMaxSize - Clip1 ), Ammo1 ) );
			return;
		}
		int wanted = Math.Max( 0, Math.Min( amount, ClipMaxSize - Clip1 ) );
		if ( wanted > 0 )
			Clip1 += TakeReserveAmmo( PrimaryAmmoType, wanted );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostAddToClip( int amount ) => AddToClip( amount );

	// The script reloads, not the base.
	public override bool CanReload() => false;
	public override void Reload() { }

	#endregion

	#region Models

	protected override void CreateViewModel()
	{
		if ( ViewModel.IsValid() || IsProxy || Holder is not PlayerController || Weapon is not { } weapon )
			return;
		if ( Game.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is not { } decl || Game.Decls.Resolve( decl ).Mesh is not { } mesh )
			return;
		var model = Model.Load( $"mount://{Mount}/{mesh}.vmdl" );
		if ( model is null || model.IsError )
			return;

		var go = new GameObject( GameObject, false, $"{DisplayName} (view)" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
		go.Tags.Add( "firstperson", "viewmodel" );
		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		renderer.PlaybackRate = 0;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		var view = go.AddComponent<Doom3WeaponView>();
		view.Renderer = renderer;
		view.Weapon = this;
		view.Offset = Game.Decls.Resolve( decl ).Offset;
		go.Enabled = true;
		ViewModel = go;
		ApplySkin();
	}

	protected override void CreateWorldModel()
	{
		DestroyWorldModel();
		var holder = HolderRenderer;
		if ( !holder.IsValid() || Weapon is not { } weapon )
			return;
		// Its model in hands is the one for third person, or else the one that lies in the world.
		string path = Game.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is { } decl && Game.Decls.Resolve( decl ).Mesh is { } mesh ? mesh : weapon.PickupModel;
		var model = path is null ? null : Model.Load( $"mount://{Mount}/{path}.vmdl" );
		if ( model is null || model.IsError )
			return;

		var bone = holder.GetBoneObject( HoldBone ) ?? holder.GameObject;
		var go = new GameObject( bone, true, DisplayName );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.LocalTransform = new Transform( 0, WorldModelAngles.ToRotation() );
		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		if ( HasGroup( model, MeshBuilder.GroupWithoutLast( null ) ) )
			UseGroup( renderer, MeshBuilder.GroupWithoutLast( null ) );
		WorldModel = go;
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		if ( ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { } weaponView )
			weaponView.Place( camera, view );
	}

	string skin;

	/// <summary>Draw the view model with a skin, by its name (<c>setSkin</c>). Empty is its own materials.</summary>
	void SetSkin( string name )
	{
		skin = string.IsNullOrWhiteSpace( name ) ? null : DeclName.Normalize( name );
		ApplySkin();
	}

	void ApplySkin()
	{
		if ( !ViewModel.IsValid() || ViewModel.GetComponent<SkinnedModelRenderer>() is not { } renderer )
			return;
		// Skins are material groups, named without "skins/" (see ModelSkins). Each has a copy without what's drawn last,
		// which here is its muzzle flashes: sprites that the game shows only for a moment after a shot (by parm4), which
		// isn't done, so they're left out.
		var group = skin is null ? "default" : skin.StartsWith( "skins/" ) ? skin["skins/".Length..] : skin;
		if ( !HasGroup( renderer.Model, group ) )
			group = "default";
		var withoutFlashes = MeshBuilder.GroupWithoutLast( group );
		UseGroup( renderer, HasGroup( renderer.Model, withoutFlashes ) ? withoutFlashes : group );
	}

	internal static bool HasGroup( Model model, string group ) =>
		model is not null && Enumerable.Range( 0, model.MaterialGroupCount ).Any( x => model.GetMaterialGroupName( x ) == group );

	/// <summary>
	/// Draw a renderer's model with one of its material groups, by putting each of the group's materials in place of
	/// the first group's. Choosing the group by name (<see cref="ModelRenderer.MaterialGroup"/>) has the engine draw
	/// some surfaces with another surface's material: once any group was chosen, even "default", the chaingun's
	/// muzzle flash came out as a square of the gun's own texture, and choosing none again didn't undo it.
	/// </summary>
	internal static void UseGroup( ModelRenderer renderer, string group )
	{
		var model = renderer.Model;
		if ( model is null || model.MaterialGroupCount == 0 )
			return;
		var first = model.GetMaterials( 0 ).ToArray();
		int index = model.GetMaterialGroupIndex( group ?? "" );
		var chosen = index > 0 ? model.GetMaterials( index ).ToArray() : first;
		var all = model.Materials;
		for ( int i = 0; i < all.Length; i++ )
		{
			int slot = Array.IndexOf( first, all[i] );
			renderer.Materials.SetOverride( i, slot >= 0 && slot < chosen.Length && chosen[slot] != first[slot] ? chosen[slot] : null );
		}
	}

	#endregion

	#region Animation

	/// <summary>What the view model is playing, which the script times itself by whether or not it's seen.</summary>
	sealed class Playing
	{
		public string Name;
		public string Sequence;
		public float Duration;
		public float FrameRate;
		public bool IsCycle;
		public IReadOnlyList<FrameCommand> Commands;
		public int NextCommand;
		public float Start;
		public float Time => global::Sandbox.Time.Now - Start;

		/// <summary>How long it takes to blend in from what was playing, in seconds.</summary>
		public float BlendTime;

		/// <summary>Which one it is, so that an animation played again is seen to start over.</summary>
		public int Serial;
	}

	Playing playing;
	int playSerial;

	/// <summary>
	/// The frames that the next animation blends in over, which the last state change set (<c>weaponState</c>) and that
	/// playing it clears, as in the game (gamex86.dll).
	/// </summary>
	float animBlendFrames;

	/// <summary>The rate that the game counts blend frames at, whatever an animation's own (gamex86.dll).</summary>
	const float BlendFrameRate = 24;

	/// <summary>
	/// The sequence of the view model, how far into it it is, which time it's been played and how long it blends in
	/// over, for <see cref="Doom3WeaponView"/>.
	/// </summary>
	internal (string Sequence, float Time, int Serial, float BlendTime) AnimationPose
	{
		get
		{
			if ( playing is null )
				return default;
			float time = playing.IsCycle && playing.Duration > 0 ? playing.Time % playing.Duration : Math.Min( playing.Time, playing.Duration );
			return (playing.Sequence, time, playing.Serial, playing.BlendTime);
		}
	}

	/// <summary>
	/// The animation that a name stands for, as the game finds it (gamex86.dll). A name that ends in a digit is that
	/// animation alone. Any other stands for every animation that's it, or it followed by digits, one of which is chosen
	/// at random: the scripts play "fire", "raise" and "reload_loop", which models have as "fire1" to "fire3", "raise1"
	/// and "reload_loop1" to "reload_loop3".
	/// </summary>
	Playing Resolve( string name, bool cycle )
	{
		if ( Weapon is not { } weapon || Game.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is not { } decl || string.IsNullOrEmpty( name ) )
			return null;
		var animations = Game.Decls.Resolve( decl ).Animations;
		var found = char.IsAsciiDigit( name[^1] )
			? animations.Where( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToArray()
			: animations.Where( x => x.Name.TrimEnd( "0123456789".ToCharArray() ).Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToArray();
		if ( found.Length == 0 )
			return null;

		var (animName, paths) = found[System.Random.Shared.Next( found.Length )];
		int index = System.Random.Shared.Next( paths.Count );
		var (frames, rate) = Game.AnimationLength( paths[index] );
		return new Playing
		{
			Name = animName,
			Sequence = paths.Count > 1 ? $"{animName}_{index + 1}" : animName,
			FrameRate = rate,
			Duration = rate > 0 ? Math.Max( frames - 1, 0 ) / rate : 0,
			IsCycle = cycle,
			Commands = FrameCommandsOf( decl, animName ),
			Start = Time.Now,
			BlendTime = Math.Max( animBlendFrames, 0 ) / BlendFrameRate,
			Serial = ++playSerial,
		};
	}

	IReadOnlyList<FrameCommand> FrameCommandsOf( ModelDecl decl, string animation )
	{
		for ( int depth = 0; decl is not null && depth < 16; depth++ )
		{
			if ( decl.FrameCommands.TryGetValue( animation, out var commands ) )
				return commands.OrderBy( x => x.Frame ).ToArray();
			decl = decl.Parent is null ? null : Game.Decls.Models.GetValueOrDefault( decl.Parent );
		}
		return [];
	}

	/// <summary><c>playAnim</c>: play an animation once, blending into it from what was playing.</summary>
	void PlayAnim( string name )
	{
		playing = Resolve( name, false ) ?? playing;
		animBlendFrames = 0;
	}

	/// <summary><c>playCycle</c>: play an animation over and over, blending into it from what was playing.</summary>
	void PlayCycle( string name )
	{
		playing = Resolve( name, true ) ?? playing;
		animBlendFrames = 0;
	}

	/// <summary>
	/// <c>animDone</c>: whether the animation is within so many frames of its end, which is where the game starts to
	/// blend into the next. Frames are counted at 24 a second, as the game counts them (gamex86.dll).
	/// </summary>
	bool AnimDone( float blendFrames ) =>
		playing is null || !playing.IsCycle && playing.Time >= playing.Duration - blendFrames / BlendFrameRate;

	/// <summary>Run the frame commands that the animation has reached since it last did.</summary>
	void UpdateFrameCommands()
	{
		if ( playing is not { Commands.Count: > 0 } current )
			return;
		float time = current.Time;
		if ( current.IsCycle && current.Duration > 0 && time >= current.Duration )
		{
			// Around again: those after where it was are run, then it starts over.
			while ( current.NextCommand < current.Commands.Count )
				RunFrameCommand( current.Commands[current.NextCommand++] );
			current.Start += current.Duration * MathF.Floor( time / current.Duration );
			current.NextCommand = 0;
			time = current.Time;
		}
		while ( current.NextCommand < current.Commands.Count && (current.Commands[current.NextCommand].Frame - 1) / Math.Max( current.FrameRate, 1 ) <= time )
			RunFrameCommand( current.Commands[current.NextCommand++] );
	}

	void RunFrameCommand( FrameCommand command )
	{
		var argument = command.Arguments.Count > 0 ? command.Arguments[0] : null;
		if ( command.Command.StartsWith( "sound" ) )
		{
			var channel = command.Command == "sound" ? null : command.Command["sound".Length..].TrimStart( '_' );
			PlaySound( argument, channel );
		}
		else if ( command.Command == "object_call" )
		{
			// The only ones that weapons that are supported call.
			if ( argument == "GrenadeNade" ) GrenadeNade();
			else if ( argument == "GrenadeNoNade" ) GrenadeNoNade();
		}
		else if ( command.Command == "skin" )
		{
			SetSkin( argument );
		}
	}

	#endregion

	#region Sounds

	readonly Dictionary<string, SoundHandle> channels = [];

	/// <summary>A sound shader that it names by a key, such as <c>snd_lowammo</c>, or by itself.</summary>
	SoundEvent FindSound( string shaderOrKey )
	{
		if ( string.IsNullOrWhiteSpace( shaderOrKey ) || Game is not { } game )
			return null;
		if ( shaderOrKey.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) )
			shaderOrKey = Weapon?.Sounds.GetValueOrDefault( shaderOrKey );
		return game.FindSound( shaderOrKey );
	}

	/// <summary>
	/// Play a sound from the weapon, for everyone (<c>startSound</c>). A sound on a channel stops what was playing on it.
	/// </summary>
	/// <param name="channel">Null for none, so that it stops nothing.</param>
	void PlaySound( string shaderOrKey, string channel )
	{
		var shader = shaderOrKey?.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) == true ? Weapon?.Sounds.GetValueOrDefault( shaderOrKey ) : shaderOrKey;
		if ( string.IsNullOrWhiteSpace( shader ) )
			return;
		BroadcastSound( shader, channel ?? "" );
	}

	[Rpc.Broadcast]
	void BroadcastSound( string shader, string channel )
	{
		if ( Application.IsDedicatedServer || FindSound( shader ) is not { } sound )
			return;
		if ( channel.Length > 0 && channels.Remove( channel, out var previous ) && previous.IsValid() )
			previous.Stop();
		var handle = GameObject.PlaySound( sound );
		if ( handle.IsValid() && !IsProxy && Holder is PlayerController )
			handle.SpacialBlend = 0;
		if ( channel.Length > 0 && handle.IsValid() )
			channels[channel] = handle;
	}

	void StopSound( string channel ) => BroadcastStop( channel );

	[Rpc.Broadcast]
	void BroadcastStop( string channel )
	{
		if ( channels.Remove( channel, out var handle ) && handle.IsValid() )
			handle.Stop();
	}

	void StopAllSounds()
	{
		foreach ( var handle in channels.Values )
		{
			if ( handle.IsValid() )
				handle.Stop();
		}
		channels.Clear();
	}

	#endregion

	#region Attacks

	/// <summary>Where shots come from: the eye of whoever holds it.</summary>
	Ray Eye => Holder is PlayerController player ? player.EyeTransform.ForwardRay : AimRay;

	/// <summary>The barrel of the view model, if it has one, else the eye.</summary>
	Vector3 Barrel
	{
		get
		{
			if ( ViewModel.IsValid() && ViewModel.GetComponent<SkinnedModelRenderer>() is { } renderer
				&& (renderer.TryGetBoneTransform( "barrel", out var barrel ) || renderer.TryGetBoneTransform( "flash", out barrel )) )
				return barrel.Position;
			return Eye.Position;
		}
	}

	/// <summary>
	/// <c>launchProjectiles</c>: spend ammo and launch so many projectiles, as the game does (gamex86.dll). Bullets are
	/// projectiles too. They start at the eye, or at the barrel if they're <c>launchFromBarrel</c>, with the speed of
	/// whoever holds it added to theirs. Each is off from where the eye looks by an angle of up to
	/// <paramref name="spread"/> degrees, chosen evenly, in a direction chosen evenly around it.
	/// </summary>
	/// <param name="fuseOffset">How much of a projectile's fuse has burnt already.</param>
	/// <param name="launchPower">What its speed is multiplied by.</param>
	/// <param name="damagePower">What its damage is multiplied by.</param>
	void LaunchProjectiles( int count, float spread, float fuseOffset, float launchPower, float damagePower )
	{
		if ( Weapon?.Projectile is not { } projectile )
			return;
		if ( IsHeld && UsesAmmo && !TakePrimaryAmmo( Math.Max( Weapon.AmmoRequired, 1 ) ) )
			return;

		TimeSinceShoot = 0;
		ShowFlash();
		var eye = Holder is PlayerController player ? player.EyeTransform : new Transform( AimRay.Position, Rotation.LookAt( AimRay.Forward ) );
		var origin = projectile.LaunchFromBarrel ? Barrel : eye.Position;
		var velocity = Holder is PlayerController holder ? holder.Velocity : Vector3.Zero;
		HostLaunch( projectile.Name, origin, eye.Rotation, Math.Max( count, 1 ), spread, fuseOffset, launchPower, damagePower, velocity );
		ShootEffects();
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostLaunch( string projectile, Vector3 origin, Rotation aim, int count, float spread, float fuseOffset, float launchPower, float damagePower, Vector3 velocity )
	{
		var attacker = Holder?.GameObject ?? GameObject;
		for ( int i = 0; i < Math.Min( count, 64 ); i++ )
		{
			var direction = Spread( aim, spread );
			Doom3Projectile.Launch( Scene, Game, projectile, origin, Rotation.LookAt( direction, aim.Up ), fuseOffset, launchPower, damagePower, attacker, GameObject, velocity );
		}
	}

	/// <summary>A direction up to so many degrees from where something aims, as the game chooses it.</summary>
	static Vector3 Spread( Rotation aim, float degrees )
	{
		float angle = MathF.Sin( (System.Random.Shared.Float( 0, 1 ) * degrees).DegreeToRadian() );
		float spin = System.Random.Shared.Float( 0, 1 ) * MathF.PI * 2;
		return (aim.Forward + aim.Up * (angle * MathF.Sin( spin )) - aim.Right * (angle * MathF.Cos( spin ))).Normal;
	}

	/// <summary>
	/// <c>melee</c>: hit whatever's within <c>melee_distance</c> of the eye, with the damage of <c>def_melee</c>. Its
	/// sound, from that damage, is chosen as the game does (gamex86.dll): <c>snd_miss</c> if nothing's hit or the
	/// weapon isn't <c>impact_damage_effect</c>; else <c>snd_hit</c> for what bleeds, which characters are taken to
	/// do; else <c>snd_&lt;type&gt;</c> for what the surface is made of, then <c>snd_metal</c>. Berserk's
	/// <c>snd_hit_berserk</c> isn't played, since there's no berserk.
	/// </summary>
	void Melee()
	{
		if ( Weapon is not { Melee: { } damage } weapon )
			return;
		var tr = BulletTrace( Eye, weapon.MeleeDistance, 0 ).Run();
		PostWeaponEvent( WeaponEvents.Attack );
		var sound = damage.Sounds.GetValueOrDefault( "snd_miss" );
		if ( !tr.Hit )
		{
			BroadcastMeleeSound( sound, tr.EndPosition );
			return;
		}
		ShootBullet( tr, damage.Damage, damage.Push > 0 ? damage.Push / 10 : BulletForce, ["melee"], false );
		if ( weapon.ImpactDamageEffect )
		{
			var type = Doom3Surfaces.TypeOf( tr.Surface, tr.GameObject );
			sound = Doom3Surfaces.Bleeds( tr.GameObject ) ? damage.Sounds.GetValueOrDefault( "snd_hit" )
				: (type is null ? null : damage.Sounds.GetValueOrDefault( $"snd_{type}" )) ?? damage.Sounds.GetValueOrDefault( "snd_metal" );
		}
		BroadcastMeleeSound( sound, tr.HitPosition );
	}

	[Rpc.Broadcast]
	void BroadcastMeleeSound( string shader, Vector3 position )
	{
		if ( !Application.IsDedicatedServer && FindSound( shader ) is { } sound )
			Sound.Play( sound, position );
	}

	/// <summary>Shots are projectiles, whose impacts are their own.</summary>
	protected override void OnShootImpact( in ShotEffect shot ) { }

	PointLight flash;
	TimeUntil flashOff;

	/// <summary>The light of a shot, at the muzzle, for <c>flashTime</c>.</summary>
	void ShowFlash() => BroadcastFlash();

	/// <summary>
	/// Where the light of a shot is: as in the game (gamex86.dll), at the view model's <c>flash</c> bone, brought back
	/// toward the eye by 8 units, and short of whatever's between. Without a view model, at the barrel.
	/// </summary>
	Vector3 FlashOrigin
	{
		get
		{
			if ( Holder is not PlayerController player || !ViewModel.IsValid() || ViewModel.GetComponent<SkinnedModelRenderer>() is not { } renderer
				|| !renderer.TryGetBoneTransform( "flash", out var bone ) )
				return Barrel;
			var eye = player.EyeTransform.Position;
			var tr = Scene.Trace.Ray( eye, bone.Position ).WithoutTags( "trigger", "playerclip" ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
			var reach = tr.EndPosition - eye;
			return eye + reach.Normal * MathF.Max( reach.Length - 8, 0 );
		}
	}

	[Rpc.Broadcast]
	void BroadcastFlash()
	{
		if ( Application.IsDedicatedServer || Weapon is not { FlashRadius: > 0, FlashIsPointLight: true } weapon || weapon.ScriptObject == "weapon_flashlight" )
			return;
		if ( !flash.IsValid() )
		{
			var go = new GameObject( GameObject, true, "muzzle flash" );
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			flash = go.AddComponent<PointLight>();
			flash.Shadows = false;
		}
		flash.Radius = weapon.FlashRadius;
		flash.LightColor = weapon.FlashColor * LightScale;
		flash.Enabled = true;
		flashOff = weapon.FlashTime > 0 ? weapon.FlashTime : DefaultFlashTime;
	}

	SpotLight flashlight;
	bool flashlightOn;

	/// <summary>How far in front of the eye the flashlight's light is, to be clear of the holder's head.</summary>
	const float FlashlightAhead = 16;

	/// <summary><c>flashlight</c>: turn the light of the flashlight on or off, for everyone.</summary>
	void SetFlashlight( bool on ) => BroadcastFlashlight( on );

	[Rpc.Broadcast]
	void BroadcastFlashlight( bool on ) => flashlightOn = on;

	/// <summary>
	/// A projected light from the eye: as far as <c>flashTarget</c>, as wide as <c>flashRight</c> and <c>flashUp</c>. Its
	/// image (<c>mtr_flashShader</c>) isn't used.
	/// </summary>
	void UpdateLights()
	{
		if ( flash.IsValid() && flash.Enabled )
		{
			flash.WorldPosition = FlashOrigin;
			if ( flashOff )
				flash.Enabled = false;
		}

		bool shown = flashlightOn && IsActive && IsHeld && Weapon is { FlashIsPointLight: false } && !Application.IsDedicatedServer;
		if ( !shown )
		{
			if ( flashlight.IsValid() )
				flashlight.Enabled = false;
			return;
		}
		var weapon = Weapon;
		if ( !flashlight.IsValid() )
		{
			var go = new GameObject( GameObject, true, "flashlight" );
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			flashlight = go.AddComponent<SpotLight>();
			flashlight.Shadows = true;
		}
		float reach = weapon.FlashTarget.Length;
		float across = MathF.Max( weapon.FlashRight.Length, weapon.FlashUp.Length );
		flashlight.Radius = reach > 0 ? reach : 1280;
		flashlight.ConeOuter = reach > 0 ? MathF.Atan( across / reach ).RadianToDegree() : 30;
		flashlight.ConeInner = flashlight.ConeOuter * 0.5f;
		flashlight.LightColor = weapon.FlashColor * LightScale;
		flashlight.Enabled = true;
		// In front of the head, not at the eye: s&box lights can't leave one body out of their shadows, and from inside
		// the head the holder's own body (drawn for its shadow) shadows much of what the light reaches. Short of walls.
		var eye = Holder is PlayerController holder ? holder.EyeTransform : WorldTransform;
		var origin = eye.Position;
		if ( Holder is PlayerController player )
		{
			var tr = Scene.Trace.Ray( origin, origin + eye.Forward * FlashlightAhead ).WithoutTags( "trigger", "playerclip" )
				.IgnoreGameObjectHierarchy( player.GameObject ).Run();
			origin += eye.Forward * MathF.Max( tr.Distance - 4, 0 );
		}
		flashlight.WorldTransform = new Transform( origin, eye.Rotation );
	}

	#endregion

	#region Running

	/// <summary>Whether the trigger is held (<c>WEAPON_ATTACK</c>) and reload was pressed (<c>WEAPON_RELOAD</c>).</summary>
	bool attackHeld, reloadPressed;

	/// <summary>A change of state, which a script's state yields to go to another (<c>weaponState</c>).</summary>
	/// <param name="BlendFrames">How many frames the next animation blends in over (<c>weaponState</c>'s second argument).</param>
	sealed record StateChange( Func<IEnumerable<object>> Next, float BlendFrames );

	static StateChange Goto( Func<IEnumerable<object>> next, float blendFrames = 0 ) => new( next, blendFrames );

	/// <summary>Go to a state, blending the next animation in over as many frames as a script's define says, such as <c>FIRE_TO_IDLE</c>.</summary>
	StateChange Goto( Func<IEnumerable<object>> next, string blend ) => new( next, Define( blend, 0 ) );

	IEnumerator<object> thread;

	/// <summary>Stop running the script, until it's raised again.</summary>
	void StopScript()
	{
		thread?.Dispose();
		thread = null;
	}

	/// <summary>Run its script until it waits for the next frame.</summary>
	void RunScript()
	{
		thread ??= Init().GetEnumerator();
		// Changes of state follow each other at once. More than this many in a frame would be a loop.
		for ( int i = 0; i < 8 && thread is not null; i++ )
		{
			if ( !thread.MoveNext() )
			{
				thread = null;
				return;
			}
			if ( thread.Current is not StateChange change )
				return;
			thread.Dispose();
			animBlendFrames = change.BlendFrames;
			thread = change.Next().GetEnumerator();
		}
	}

	/// <summary>Wait so many seconds (<c>sys.wait</c>), a frame at a time.</summary>
	static IEnumerable<object> Wait( float seconds )
	{
		var end = Time.Now + seconds;
		while ( Time.Now < end )
			yield return null;
	}

	protected override void OnControl()
	{
		attackHeld = Input.Down( "attack1" );
		reloadPressed = Input.Pressed( "reload" );
		RunScript();
		UpdateFrameCommands();
	}

	/// <summary>For NPCs and others that pull the trigger without the script: one shot or swing, as the script's would be.</summary>
	public override void PrimaryAttack()
	{
		if ( Weapon is not { } weapon )
			return;
		if ( weapon.Melee is not null )
			Melee();
		else
			LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), weapon.Spread, 0, 1, 1 );
	}

	protected override void OnEquipped()
	{
		StopScript();
		playing = null;
		base.OnEquipped();
	}

	protected override void OnHolstered()
	{
		StopScript();
		OnScriptDestroyed();
		StopAllSounds();
		flashlightOn = false;
		base.OnHolstered();
	}

	protected override void OnDisabled()
	{
		StopAllSounds();
		if ( flashlight.IsValid() ) flashlight.Enabled = false;
		if ( flash.IsValid() ) flash.Enabled = false;
		base.OnDisabled();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( GetComponent<ModelRenderer>( true ) is { } loose )
			loose.Enabled = !IsHeld;
		UpdateLights();
	}

	protected override bool OnDrop()
	{
		var player = Owner;
		if ( !player.IsValid() )
			return base.OnDrop();
		var eye = player.EyeTransform;
		Network.DropOwnership();
		GameObject.SetParent( null, true );
		GameObject.Enabled = true;
		WorldPosition = eye.Position + eye.Forward * 32;
		if ( GetComponent<Rigidbody>( true ) is { } body )
			body.Velocity = player.Velocity + eye.Forward * 200 + Vector3.Up * 100;
		return true;
	}

	#endregion
}
