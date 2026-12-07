using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The shader parms of the weapon's models, which their materials read: the muzzle flashes are shown only while
/// <c>( time + parm4 ) * N &lt; 1</c>, the plasma gun's nozzle strips by parms 5 and 6, the BFG's flare and blast by its
/// colour (parms 0 to 2). As base gamex86.dll sets them:
/// <list type="bullet">
/// <item>A new weapon (Clear, 0x100a3460): parms 0 to 3 are 1, 4 to 7 are 0 (0x100a357f..0x100a35a3).</item>
/// <item>Each launch of projectiles (launchProjectiles, 0x100a6a4e..0x100a6b20): parm 5 a random number from -1 to 1 and
/// parm 4 minus the time in seconds, on the view model, and the same two on the world model (idEntity::SetShaderParm).</item>
/// <item>Each frame of a weapon with <c>nozzleFx</c> (0x100a1a70, from PresentWeapon 0x100a65ea, after its script): with
/// <c>t</c> the time since the attack button was last held with something to fire, plus 1 ms, parm 5 is
/// <c>t / nozzleFxFade</c> and parm 6 is <c>1 - t / nozzleFxFade</c> while <c>t</c> is under <c>nozzleFxFade</c>
/// (default 1500 ms), else 1 and 0. Only the view model's.</item>
/// <item>The script's <c>setShaderParm</c> and <c>setColor</c> (parms 0 to 2): the view model's only.</item>
/// </list>
/// The dhewm3 trace of the view and world model's parms (<c>record entity name:player1_weapon*</c>) shows the same values at
/// the same frames (pistol, plasma gun, BFG, machinegun). Each model's materials that read parms are drawn with
/// <see cref="LiveMaterial"/>s of their own, rewritten when the parms change. Their time is the scene's (time offset 0), and
/// parm 4 is minus the scene's time on the machine that draws it, so <c>time + parm4</c> is the time since the shot there;
/// the game's clock isn't needed, and other machines stamp the shot with their own clock when they're told of it.
/// </summary>
public sealed partial class Doom3Weapon
{
	/// <summary>The default of <c>nozzleFxFade</c> (GetWeaponDef, 0x100a4573: "1500").</summary>
	const int DefaultNozzleFade = 1500;

	/// <summary>A model's twelve shader parms and the live materials that draw them.</summary>
	sealed class ModelParms
	{
		public readonly float[] Values = new float[Expression.ParmCount];

		ModelRenderer renderer;
		Model model;
		Material[] bases = [];
		LiveMaterial[] live = [];
		bool dirty = true;

		public ModelParms() => Reset();

		/// <summary>As a new weapon has them: parms 0 to 3 are 1, the rest 0.</summary>
		public void Reset()
		{
			for ( int i = 0; i < Values.Length; i++ )
				Values[i] = Expression.DefaultParm( i );
			dirty = true;
		}

		public void Set( int index, float value )
		{
			if ( index < 0 || index >= Values.Length || Values[index] == value )
				return;
			Values[index] = value;
			dirty = true;
		}

		/// <summary>
		/// Takes a renderer's materials as they are now (its model's, or its skin's by per-index overrides) as the ones the
		/// parms are drawn into. Called when the model is made and after each skin change.
		/// </summary>
		public void Bind( ModelRenderer target )
		{
			Release();
			renderer = target;
			model = target?.Model;
			if ( model is null )
				return;
			var all = model.Materials;
			bases = new Material[all.Length];
			live = new LiveMaterial[all.Length];
			for ( int i = 0; i < all.Length; i++ )
				bases[i] = target.Materials.GetOverride( i ) ?? all[i];
			dirty = true;
		}

		/// <summary>Puts the parms into the materials that read them, if they changed.</summary>
		public void Apply( IdTech4Mount mount )
		{
			if ( !dirty || mount is null || !renderer.IsValid() || renderer.Model != model || model is null )
				return;
			dirty = false;
			for ( int i = 0; i < bases.Length; i++ )
			{
				if ( Doom3ShaderParms.DeclOf( mount, bases[i] ) is not { HasParms: true } declared )
					continue;
				if ( live[i] is null )
				{
					live[i] = LiveMaterial.Build( mount, declared, Values, 0 );
					renderer.Materials.SetOverride( i, live[i].Material );
				}
				else if ( live[i].Update( mount, declared, Values, 0 ) )
				{
					renderer.Materials.SetOverride( i, live[i].Material );
				}
			}
		}

		/// <summary>Puts back the materials it replaced and lets its live materials go.</summary>
		public void Release()
		{
			for ( int i = 0; i < live.Length; i++ )
			{
				if ( live[i] is null )
					continue;
				if ( renderer.IsValid() && renderer.Model == model )
					renderer.Materials.SetOverride( i, bases[i] == model.Materials[i] ? null : bases[i] );
				live[i].Release();
				live[i] = null;
			}
			renderer = null;
			model = null;
			bases = [];
			live = [];
		}
	}

	readonly ModelParms viewParms = new();
	readonly ModelParms worldParms = new();

	/// <summary>
	/// Sorting a model's blended draws as translucent (see <see cref="Doom3TranslucentDraws.Reclassify"/>) is done once per scene
	/// object, which a renderer can make again: the ones it was done for.
	/// </summary>
	SceneObject viewSorted, worldSorted;

	/// <summary>The script's <c>setShaderParm</c>: the view model's parm.</summary>
	void SetViewParm( int parm, float value ) => viewParms.Set( parm, value );

	/// <summary>A new weapon taken out (the game's Clear in GetWeaponDef): the view model's parms as they start.</summary>
	void ResetViewParms() => viewParms.Reset();

	/// <summary>A launch of projectiles on this machine: the view model's parms 4 and 5, and the world model's everywhere.</summary>
	void ShotParms()
	{
		float diversity = System.Random.Shared.Float( -1, 1 );
		viewParms.Set( 5, diversity );
		viewParms.Set( 4, -Time.Now );
		BroadcastShotParms( diversity );
	}

	/// <summary>The world model's parms 4 and 5 for a shot, on every machine, with its own clock.</summary>
	[Rpc.Broadcast]
	void BroadcastShotParms( float diversity )
	{
		if ( Application.IsDedicatedServer )
			return;
		worldParms.Set( 5, diversity );
		worldParms.Set( 4, -Time.Now );
		// The end of launchProjectiles (0x100a74c1): the muzzle smoke starts (see UpdateSmoke)
		smokeStartMs = Doom3ParticleSystem.SmokeNow;
	}

	/// <summary>
	/// The nozzle glow's parms 5 and 6 on the view model (0x100a1a70), for a weapon with <c>nozzleFx</c>, after its script's
	/// frame. The glow light it also places (<c>nozzleGlow*</c>) isn't made.
	/// </summary>
	void UpdateNozzle( int timeMs )
	{
		if ( script is null || Weapon is null )
			return;
		var world = (Weapons.IWeaponWorld)this;
		if ( world.Key( "nozzleFx" ) is not { } flag || !int.TryParse( flag.Trim(), out int on ) || on == 0 )
			return;
		int fade = world.Key( "nozzleFxFade" ) is { } text && int.TryParse( text.Trim(), out int value ) ? value : DefaultNozzleFade;
		int since = timeMs - script.AttackTime + 1;
		float a = 1, b = 0;
		if ( since < fade && fade != 0 )
		{
			a = since / (float)fade;
			b = 1 - a;
		}
		viewParms.Set( 5, a );
		viewParms.Set( 6, b );
	}

	/// <summary>Each frame: the models' blended draws sorted as translucent, and their parms put into their materials.</summary>
	void UpdateModelParms()
	{
		if ( ViewModel.IsValid() && ViewModel.GetComponent<SkinnedModelRenderer>( true ) is { } view )
		{
			if ( view.SceneObject is { } sceneObject && sceneObject.IsValid() && sceneObject != viewSorted )
			{
				Doom3TranslucentDraws.Reclassify( view );
				viewSorted = sceneObject;
			}
			viewParms.Apply( Game );
		}
		if ( WorldModel.IsValid() && WorldModel.GetComponent<SkinnedModelRenderer>( true ) is { } world )
		{
			if ( world.SceneObject is { } sceneObject && sceneObject.IsValid() && sceneObject != worldSorted )
			{
				Doom3TranslucentDraws.Reclassify( world );
				worldSorted = sceneObject;
			}
			worldParms.Apply( Game );
		}
	}

	/// <summary>Each world model's turn in the hand (see <see cref="HandTurn"/>), by mount and idle animation file.</summary>
	static readonly Dictionary<(string Mount, string Path), Rotation> handTurns = [];

	/// <summary>
	/// How the world model is turned so that the way from its origin (the grip, the game's attach joint) to its muzzle (its
	/// <c>flash</c> joint, else <c>barrel</c>) lies along the hand bone's forward axis, which is how the engine's own world
	/// models are held. Worked out from the first frame of its idle animation (the pose it's drawn in), so it's in place from
	/// the frame it's made. The game's models point every which way from their origin (pistol and machinegun along +X,
	/// plasma gun, chaingun and rocket launcher along +Z, shotgun along −Z, in their idle base frames), because the player's
	/// animations turn each attach joint; here there's one hand bone. Only the shortest turn is made, so how far each is
	/// rolled about its barrel is an assumption, and a muzzle less than 8 units from the grip (the grenade) or none (chainsaw,
	/// flashlight, BFG: no flash or barrel joint) leaves the model as it is.
	/// </summary>
	Rotation HandTurn( WeaponDescription weapon )
	{
		if ( Game is not { } game || game.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is not { } decl )
			return Rotation.Identity;
		var idle = game.Decls.Resolve( decl ).Animations.FirstOrDefault( x => x.Name.Equals( "idle", StringComparison.OrdinalIgnoreCase ) ).Paths;
		if ( idle is not { Count: > 0 } || !game.Files.Has( idle[0] ) )
			return Rotation.Identity;
		var key = (Mount, idle[0]);
		if ( handTurns.TryGetValue( key, out var known ) )
			return known;

		var turn = Rotation.Identity;
		try
		{
			var animation = new Md5Anim( game.Files.ReadText( idle[0] ) );
			if ( animation.FrameCount > 0 )
			{
				var frame = animation.ReadFrame( 0 );
				// As the model loader poses it: the origin stays where it is.
				frame[0] = frame[0].WithPosition( Vector3.Zero );
				var pose = Md5Anim.ToModel( frame, x => animation.Joints[x].Parent );
				int muzzle = IndexOf( animation, "flash" );
				if ( muzzle < 0 )
					muzzle = IndexOf( animation, "barrel" );
				// In the model's space, which is the world model's object's: the renderer adds no turn of its own.
				if ( muzzle >= 0 && pose[muzzle].Position - pose[0].Position is { Length: >= 8 } local )
					turn = Rotation.FromToRotation( local.Normal, Vector3.Forward );
			}
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			Log.Warning( $"Doom 3: can't read {idle[0]}: {ex.Message}" );
		}
		handTurns[key] = turn;
		return turn;

		static int IndexOf( Md5Anim animation, string name )
		{
			for ( int i = 0; i < animation.Joints.Count; i++ )
			{
				if ( animation.Joints[i].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
					return i;
			}
			return -1;
		}
	}

	protected override void DestroyViewModel()
	{
		viewParms.Release();
		viewSorted = null;
		base.DestroyViewModel();
	}

	protected override void DestroyWorldModel()
	{
		worldParms.Release();
		worldSorted = null;
		base.DestroyWorldModel();
	}
}
