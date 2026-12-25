using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// A kind of ammo, which weapons that use it share.
/// </summary>
/// <param name="title">What the game calls it.</param>
/// <param name="limit">How much players can carry (<c>max_ammo_</c> of the player's entityDef).</param>
sealed class AmmoLoader( string title, int limit ) : ResourceLoader<IdTech4Mount>
{
	protected override object Load() => new BaseAmmoResource { Title = title, MaxReserve = limit };
}

/// <summary>
/// Builds the prefab of an item that lies in the world until it's picked up.
/// </summary>
abstract class ItemPrefabLoader : ResourceLoader<IdTech4Mount>
{
	/// <summary>Smaller than this and they're hard to see and fall through floors.</summary>
	const float MinSize = 2;

	/// <summary>
	/// What lies there to be picked up, which monsters walk through: in dhewm3 a sabaoth's floor stays level over a hidden
	/// BFG and a pack of cells.
	/// </summary>
	internal const string Tag = "doom3item";

	PrefabFile prefab;

	/// <summary>What it's called, and the path of its model.</summary>
	protected abstract (string Title, string Model) Describe();

	/// <summary>Add what it does.</summary>
	protected abstract void Build( GameObject root );

	/// <summary>For one without a model in the world: the path of a model its spawn menu icon is drawn from, or null.</summary>
	protected virtual string IconModel() => null;

	protected override object Load()
	{
		var (title, modelPath) = Describe();
		var modelUrl = modelPath is null ? null : $"mount://{Host.Ident}/{modelPath}.vmdl";
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "Group", Host.Title );
		// The engine's thumbnail of a prefab draws its PreviewModel (in a renderer of its own when the prefab has none);
		// without one, the prefab's own objects, which for one without a model is nothing.
		var previewPath = modelPath ?? IconModel();
		if ( previewPath is not null )
			builder = builder.WithMetadata( "PreviewModel", $"mount://{Host.Ident}/{previewPath}.vmdl" );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "removable", Tag );
			var model = modelUrl is null ? null : Model.Load( modelUrl );
			if ( model is { IsError: false } )
			{
				var renderer = root.AddComponent<ModelRenderer>();
				renderer.Model = model;
				// Without muzzle flashes and the like, which the game shows only for a moment.
				if ( Doom3Weapon.HasGroup( model, MeshBuilder.GroupWithoutLast( null ) ) )
					renderer.MaterialGroup = MeshBuilder.GroupWithoutLast( null );
				renderer.RenderType = MapBuilder.ShadowsOf( Host, renderer, null, false );
				var box = root.AddComponent<BoxCollider>();
				box.Center = model.Bounds.Center;
				box.Scale = Vector3.Max( model.Bounds.Size, MinSize );
			}
			root.AddComponent<Rigidbody>();
			Build( root );
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}

/// <summary>
/// Builds the prefab of a weapon, to be picked up and carried.
/// </summary>
sealed class WeaponPrefabLoader( WeaponDescription weapon ) : ItemPrefabLoader
{
	/// <summary>
	/// Its model in the world; one without (the artifact's def names the engine's placeholder, <c>_DEFAULT</c>, a box) lies as
	/// its third-person model, which is the mount's choice.
	/// </summary>
	protected override (string Title, string Model) Describe() =>
		(weapon.Title, weapon.PickupModel ?? (Host.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is { } decl ? Host.Decls.Resolve( decl ).Mesh : null));

	protected override void Build( GameObject root ) => root.AddComponent<Doom3Weapon>().Configure( Host, weapon );

	/// <summary>
	/// The fists have no item and no model in the world in the game (def/weapon_fists.def: model_view only), so their icon
	/// is drawn from their first-person model, the mount's choice (the tile would be empty).
	/// </summary>
	protected override string IconModel() =>
		Host.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is { } decl ? Host.Decls.Resolve( decl ).Mesh : null;
}

/// <summary>
/// Builds the prefab of an item that gives ammo.
/// </summary>
/// <param name="type">The kind of ammo, such as <c>ammo_bullets</c>.</param>
/// <param name="sound">Its <c>snd_acquire</c>, or null.</param>
sealed class AmmoPrefabLoader( string title, string model, string type, int amount, string sound ) : ItemPrefabLoader
{
	protected override (string Title, string Model) Describe() => (title, model);

	protected override void Build( GameObject root )
	{
		var pickup = root.AddComponent<Doom3Ammo>();
		pickup.Mount = Host.Ident;
		pickup.AmmoType = Host.FindAmmo( type );
		pickup.Amount = amount;
		pickup.Sound = sound;
	}
}
