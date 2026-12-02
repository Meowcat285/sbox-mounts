namespace IdTech4;

/// <summary>What reacts to being targeted, as the game's entities do to <c>activate</c>.</summary>
public interface IDoom3Activatable
{
	void Activate( GameObject activator );
}

/// <summary>
/// A map entity's name and what it targets, so that triggers and doors can find what they activate. The game's
/// targets are every key that starts with <c>target</c>.
/// </summary>
[Title( "Doom 3 Entity" ), Category( "Doom 3" ), Icon( "label" )]
public sealed class Doom3Entity : Component
{
	[Property] public string EntityName { get; set; }
	[Property] public List<string> Targets { get; set; } = [];

	/// <summary>Activate everything that this targets.</summary>
	public void ActivateTargets( GameObject activator )
	{
		foreach ( var target in Targets )
			Activate( Scene, target, activator );
	}

	/// <summary>Activate every entity with a name.</summary>
	public static void Activate( Scene scene, string name, GameObject activator )
	{
		if ( scene is null || string.IsNullOrEmpty( name ) )
			return;
		foreach ( var entity in scene.GetAllComponents<Doom3Entity>().Where( x => string.Equals( x.EntityName, name, StringComparison.OrdinalIgnoreCase ) ).ToArray() )
			foreach ( var activatable in entity.Components.GetAll<IDoom3Activatable>() )
				activatable.Activate( activator );
	}

	/// <summary>The player that a collider belongs to, if any.</summary>
	public static PlayerController PlayerOf( Collider other ) =>
		other.IsValid() ? other.GameObject.Components.GetInAncestorsOrSelf<PlayerController>() : null;
}
