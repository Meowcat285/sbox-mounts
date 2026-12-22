using System.Runtime.CompilerServices;

namespace IdTech4;

/// <summary>
/// Keeps what resources are made out of for as long as they're there themselves. The engine only does so for the native
/// side, without which there'd be nothing to tell that it's still loaded, and it would be loaded again.
/// </summary>
static class Dependencies
{
	static readonly ConditionalWeakTable<Resource, Resource[]> kept = new();

	public static void Keep( Resource user, IEnumerable<Resource> used )
	{
		if ( user is not null )
			kept.AddOrUpdate( user, used.Where( x => x is not null ).Distinct().ToArray() );
	}
}

/// <summary>
/// Settings for how resources are loaded.
/// </summary>
public static class IdTech4Resources
{
	/// <summary>
	/// Keep everything that's loaded until the game is unmounted, as the engine does by itself. Models always are (see
	/// <see cref="WeakLoader{T}.AlwaysKept"/>); this is for textures and materials.
	/// </summary>
	[ConVar( "idtech4_keep_resources" )]
	public static bool KeepLoaded { get; set; }
}

/// <summary>
/// Loads a resource that goes away once nothing uses it. The engine has loaders hold on to what they load, so all they
/// give it is something that stands in for that. It then finds the resource by its path, among those that are loaded.
/// </summary>
public abstract class WeakLoader<T> : ResourceLoader<IdTech4Mount> where T : Resource
{
	// What was last found, which has to last until the engine has found it as well.
	[SkipHotload] static T found;

	WeakReference<T> loaded;

	/// <summary>Make the resource, which has to be named after the loader's path.</summary>
	protected abstract T Create();

	/// <summary>
	/// Whether the engine is given the resource itself, which it then keeps until the game is unmounted, instead of a
	/// stand-in. A loader whose resources the engine also loads asynchronously by path needs this:
	/// <c>Model.LoadAsync</c> (spawn icons, spawning from the spawn menu) takes only a model as the result, and gives the
	/// error model for a stand-in, without looking among the loaded resources as <c>Model.Load</c> does.
	/// </summary>
	protected virtual bool AlwaysKept => false;

	bool Kept => AlwaysKept || IdTech4Resources.KeepLoaded;

	/// <summary>The resource if it's loaded, or null.</summary>
	internal T Loaded => loaded is { } weak && weak.TryGetTarget( out var resource ) && resource.IsValid() ? resource : null;

	/// <summary>Whether the engine can find a resource by the loader's path.</summary>
	bool CanFind( T resource ) => resource is not null && ResourceLibrary.TryGet<T>( Path, out var other ) && ReferenceEquals( resource, other );

	protected sealed override object Load()
	{
		var resource = Loaded;
		// Games and menus don't know of what each other have loaded.
		if ( !CanFind( resource ) )
		{
			resource = Create();
			loaded = resource is null ? null : new WeakReference<T>( resource );
		}

		if ( Kept || !CanFind( resource ) )
			return resource;

		found = resource;
		return new StandIn( this );
	}

	bool Renew()
	{
		if ( Kept )
			return false;

		var resource = Loaded;
		if ( !CanFind( resource ) )
			return false;

		found = resource;
		return true;
	}

	protected override void Shutdown()
	{
		found = null;
		base.Shutdown();
	}

	/// <summary>
	/// What the engine holds on to. It loads the resource again once this isn't valid.
	/// </summary>
	sealed class StandIn( WeakLoader<T> loader ) : IValid
	{
		public bool IsValid => loader.Renew();
	}
}
