namespace IdTech4;

/// <summary>
/// Keeps an object where a bone of an animated model is, for a part of the model that's drawn apart from it: heat haze
/// on it is drawn after everything else, which takes a model of its own (see <c>MapBuilder.AddLast</c>).
/// </summary>
[Title( "Doom 3 Bone Follower" ), Category( "Doom 3" ), Icon( "accessibility_new" )]
public sealed class Doom3BoneFollower : Component
{
	/// <summary>What's animated.</summary>
	[Property] public SkinnedModelRenderer Source { get; set; }

	/// <summary>The bone that the object is kept at.</summary>
	[Property] public string Bone { get; set; }

	protected override void OnPreRender()
	{
		if ( Source.IsValid() && Source.TryGetBoneTransform( Bone, out var transform ) )
			WorldTransform = transform;
	}
}
