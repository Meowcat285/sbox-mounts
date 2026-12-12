using IdTech4.Formats;
using IdTech4.Gui;

namespace IdTech4;

/// <summary>
/// The view model's screens and their light. From base gamex86.dll:
/// <list type="bullet">
/// <item>GetWeaponDef (0x100a4861..0x100a488f) loads the def's <c>gui</c> as the weapon's own GUI each time it's taken out
/// (FindGui with forceUnique), before its script object is made; its script's <c>setGuiParm</c>/<c>setGuiFloat</c>
/// (idEntity's, 0x1001cb40/0x1001cbc0) set its state, and UpdateGUI (0x100a0d70) the ammo, every frame after the script
/// (see <see cref="Weapons.WeaponScript"/>). The view model's <c>guiSurf entity</c> surfaces show it.</item>
/// <item>GetWeaponDef (0x100a3f83..0x100a3fda) makes the def's <c>mtr_guiLightShader</c> a point light of radius 3 with
/// no other parm set, and (0x100a40d7) finds the view model's <c>guiLight</c> joint; PresentWeapon (0x100a6803..0x100a6857)
/// puts the light on the joint, turned as it is, every frame the light has a radius and the joint is there, whether the
/// view model is shown or not. Its material (<c>lights/viewWeaponGuiLight</c>) is <c>noShadows</c>.</item>
/// <item>The world models have no GUI surfaces (the held PDA's <c>entityGui2</c> would show the world model's second GUI,
/// which nothing gives it: only the weapon's own render entity gets a GUI), so others see no screen.</item>
/// </list>
/// Everything here is the owner's: the view model exists only there, as the script runs only there.
/// </summary>
public sealed partial class Doom3Weapon
{
	GuiInstance entityGui;
	bool entityGuiFailed;

	/// <summary>The def's <c>gui</c>, or null.</summary>
	string GuiKey => ((Weapons.IWeaponWorld)this).Key( "gui" ) is { Length: > 0 } path && !string.IsNullOrWhiteSpace( path ) ? path : null;

	/// <summary>The weapon's own GUI (its def's <c>gui</c>), made when it's first wanted after the weapon is taken out; null if it has none.</summary>
	internal GuiInstance EntityGui
	{
		get
		{
			if ( entityGui is not null || entityGuiFailed )
				return entityGui;
			if ( GuiKey is not { } path || Game is not { IsMounted: true, Guis: { } resources } )
				return null;
			if ( resources.Load( GameFiles.Normalize( path ) ) is { } decl )
				entityGui = new GuiInstance( decl, new GuiState() ) { Fonts = resources.Font };
			else
				entityGuiFailed = true;
			return entityGui;
		}
	}

	/// <summary>Its GUI made new, as GetWeaponDef does each time it's taken out.</summary>
	void ResetEntityGui()
	{
		entityGui = null;
		entityGuiFailed = false;
		script?.ResetGui();
	}

	bool Weapons.IWeaponWorld.HasGui => GuiKey is not null;

	void Weapons.IWeaponWorld.SetGuiParm( string key, string value )
	{
		if ( !string.IsNullOrEmpty( key ) )
			EntityGui?.State.Set( key, value );
	}

	readonly List<Doom3WeaponScreen> screens = [];

	/// <summary>A screen for each GUI surface of the view model's mesh, from the mesh and its materials.</summary>
	void CreateScreens( GameObject viewModel, string mesh )
	{
		screens.Clear();
		bonesOf = null;
		if ( Game is not { } mount )
			return;
		int count = 0;
		foreach ( var surface in mount.GuiScreens( mesh ) )
		{
			string file = null;
			if ( surface.GuiSurf == "entity" )
			{
				if ( GuiKey is null )
					continue;
			}
			else if ( surface.GuiSurf?.EndsWith( ".gui" ) == true )
				file = GameFiles.Normalize( surface.GuiSurf );
			else
				// entity2 and entity3: the weapon's second and third GUIs, which nothing gives it.
				continue;

			var go = new GameObject( viewModel, false, $"screen {++count}" );
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
			// The view model's tags on its own object, which its panel copies: a third person camera leaves out "firstperson".
			go.Tags.Add( "firstperson", "viewmodel" );
			var panel = go.AddComponent<WorldPanel>();
			panel.PanelSize = Doom3Gui.PanelSize;
			panel.Lighting = false;
			panel.RenderOptions.Game = false;
			panel.RenderOptions.Overlay = true;
			var screen = go.AddComponent<Doom3WeaponScreen>();
			screen.Weapon = this;
			screen.Joint = surface.Joint;
			screen.Placement = surface.Placement;
			screen.FileGui = file;
			go.Enabled = true;
			screens.Add( screen );
		}
	}

	// ---- The GUI light

	PointLight guiLight;
	Doom3LightRecord guiLightRecord;
	MaterialStage guiLightStage;
	readonly List<Resource> guiLightImages = [];
	static readonly float[] guiLightParms = new float[Expression.ParmCount];

	/// <summary>The radius the game gives the light (0x100a3fb7: 3 on each axis).</summary>
	const float GuiLightRadius = 3;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeGuiLight = new( "Doom3Weapon.GuiLight" );

	/// <summary>The light of the view model's screen, if its def has <c>mtr_guiLightShader</c>, under the view model (it goes with it).</summary>
	void CreateGuiLight( GameObject viewModel )
	{
		guiLight = null;
		guiLightRecord = null;
		guiLightImages.Clear();
		if ( Application.IsDedicatedServer || Game is not { } mount || ((Weapons.IWeaponWorld)this).Key( "mtr_guiLightShader" ) is not { Length: > 0 } shader )
			return;
		var declared = mount.Decls.FindDeclaredMaterial( shader );
		guiLightStage = Doom3Light.LightStage( declared );
		var go = new GameObject( viewModel, false, "gui light" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
		guiLight = go.AddComponent<PointLight>();
		guiLight.Shadows = false;
		guiLight.Radius = new Vector3( GuiLightRadius ).Length;
		guiLightRecord = go.AddComponent<Doom3LightRecord>( true );
		var (image, falloff) = MapBuilder.RecordImages( mount, mount.Decls.FindMaterial( shader ), false, guiLightImages );
		guiLightRecord.Image = image?.Index ?? -1;
		guiLightRecord.FalloffImage = falloff?.Index ?? -1;
		guiLightRecord.Repeat = Doom3LightRecord.RepeatOf( guiLightStage, declared );
		var planes = LightPlanes.Point( new Vector3( GuiLightRadius ) );
		(guiLightRecord.S, guiLightRecord.T, guiLightRecord.Q, guiLightRecord.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
		go.Enabled = false;
	}

	/// <summary>
	/// Put the screens and the light where the view model's joints are drawn this frame, from <see cref="Doom3WeaponView"/>
	/// once it has posed the bones: <paramref name="pose"/> is every bone in the model's space, by index.
	/// </summary>
	internal void PlaceScreens( SkinnedModelRenderer renderer, Transform[] pose )
	{
		if ( screens.Count == 0 && !guiLight.IsValid() )
			return;
		var model = renderer.WorldTransform;
		if ( renderer.Model != bonesOf )
		{
			// The bones the screens and the light follow, looked up once per model.
			bonesOf = renderer.Model;
			var bones = bonesOf?.Bones;
			screenBones = screens.Select( x => bones is not null && x.IsValid() ? FindBone( bones, x.Joint )?.Index ?? -1 : -1 ).ToArray();
			lightBone = bones is not null ? FindBone( bones, "guiLight" )?.Index ?? -1 : -1;
		}
		bool visible = renderer.Enabled && pose is not null;
		for ( int i = 0; i < screens.Count; i++ )
		{
			if ( !screens[i].IsValid() )
				continue;
			int bone = i < screenBones.Length ? screenBones[i] : -1;
			bool placed = visible && bone >= 0 && bone < pose.Length;
			screens[i].Place( model, placed ? pose[bone] : default, placed );
		}

		if ( !guiLight.IsValid() )
			return;
		using var _ = ScopeGuiLight.Start();
		if ( pose is null || lightBone < 0 || lightBone >= pose.Length )
		{
			guiLight.GameObject.Enabled = false;
			return;
		}
		var at = pose[lightBone];
		guiLight.GameObject.WorldTransform = new Transform( model.PointToWorld( at.Position ), model.Rotation * at.Rotation );
		var color = Doom3Light.StageColor( guiLightStage, Time.Now, guiLightParms, Doom3ScriptSystem.Get( Scene )?.GlobalParms );
		guiLight.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		bool on = color.x > 0 || color.y > 0 || color.z > 0;
		if ( guiLight.GameObject.Enabled != on )
			guiLight.GameObject.Enabled = on;
		if ( on && !guiLightRecord.Enabled )
			guiLightRecord.Enabled = true;
		// Written now, after the bones: its own OnPreRender may have run already this frame.
		if ( on && guiLightRecord.Active )
			guiLightRecord.RewriteIfMoved();
	}

	Model bonesOf;
	int[] screenBones = [];
	int lightBone = -1;

	/// <summary>A bone by name, whatever its case: the meshes name the light's joint "guilight", the game asks for "guiLight".</summary>
	static BoneCollection.Bone FindBone( BoneCollection bones, string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return null;
		if ( bones.GetBone( name ) is { } exact )
			return exact;
		foreach ( var bone in bones.AllBones )
		{
			if ( bone.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
				return bone;
		}
		return null;
	}
}
