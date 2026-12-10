using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// The world model's surfaces that face the viewer (its muzzle flash). The game draws them as <c>deform sprite</c> and
/// <c>deform tube</c> on the skinned world mesh, turned toward whoever looks every frame; a skinned mesh here can't turn
/// its triangles (see MeshBuilder.AddSurface), so the world mesh leaves them out and each joint that moves them gets a
/// model of its own without a skeleton (<see cref="IdTech4Mount.SpriteJoints"/>), drawn by the surface shader's sprite and
/// tube deforms as any other model's. They sit on the world renderer's bone objects, so they follow its animation, take
/// the world model's parms (the flash's time and diversity, parms 4 and 5) and are hidden with it (the holder's own
/// first-person view leaves the world model out by its tags, which children take). Made on every machine.
/// </summary>
public sealed partial class Doom3Weapon
{
	sealed class WorldSprite
	{
		public ModelRenderer Renderer;
		public Doom3ModelParms Parms;
		public SceneObject Sorted;
	}

	readonly List<WorldSprite> worldSprites = [];

	static readonly ProfileScope ScopeWorldSprites = new( "Doom3Weapon.WorldSprites" );

	void AddWorldSprites( SkinnedModelRenderer renderer, string meshPath )
	{
		if ( Game is not { } game || meshPath is null || !game.IsWeaponWorldMesh( meshPath ) )
			return;
		foreach ( var (joint, model) in game.SpriteJoints( meshPath ) )
		{
			renderer.CreateBoneObjects = true;
			if ( renderer.GetBoneObject( joint ) is not { } bone )
				continue;
			var go = new GameObject( bone, true, $"sprites on {joint}" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			var sprite = go.AddComponent<ModelRenderer>();
			sprite.Model = model;
			sprite.RenderType = ModelRenderer.ShadowRenderType.Off;
			var parms = new Doom3ModelParms();
			parms.Bind( sprite );
			worldSprites.Add( new WorldSprite { Renderer = sprite, Parms = parms } );
		}
	}

	/// <summary>Each frame: the sprites' blended draws sorted as translucent and the world model's parms put into them.</summary>
	void UpdateWorldSprites()
	{
		if ( worldSprites.Count == 0 )
			return;
		using ( ScopeWorldSprites.Start() )
		{
			foreach ( var sprite in worldSprites )
			{
				if ( !sprite.Renderer.IsValid() )
					continue;
				// A run-time model that only blends draws nothing until its materials change (Doom3TranslucentDraws)
				if ( sprite.Renderer.SceneObject is { } sceneObject && sceneObject.IsValid() && sceneObject != sprite.Sorted )
				{
					Doom3TranslucentDraws.Reclassify( sprite.Renderer );
					sprite.Sorted = sceneObject;
				}
				var values = worldParms.Values;
				for ( int i = 0; i < values.Length; i++ )
					sprite.Parms.Set( i, values[i] );
				sprite.Parms.Apply( Game );
			}
		}
	}

	void RemoveWorldSprites()
	{
		foreach ( var sprite in worldSprites )
		{
			sprite.Parms.Release();
			if ( sprite.Renderer.IsValid() )
				sprite.Renderer.GameObject.Destroy();
		}
		worldSprites.Clear();
	}
}
