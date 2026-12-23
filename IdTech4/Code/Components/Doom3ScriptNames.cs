using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// Names a map's entities in its scripts' saved state by their <see cref="Doom3Entity.Number"/>. Threads belong to the
/// map's worldspawn or to nothing.
/// </summary>
sealed class Doom3ScriptNames : IScriptStateNames
{
	readonly Doom3Entity world;
	readonly Doom3ScriptSystem system;
	readonly Dictionary<int, Doom3Entity> entities = [];

	/// <summary>Those that are there now: make a new one for each write or read.</summary>
	public Doom3ScriptNames( Doom3Entity world, Doom3ScriptSystem system )
	{
		this.world = world;
		this.system = system;
		foreach ( var entity in world.Scene.Components.GetAll<Doom3Entity>( FindMode.EverythingInSelfAndDescendants ) )
			if ( entity.Number >= 0 && !Doom3Spawner.IsOwn( entity ) && !Doom3Entity.IsGone( entity.GameObject ) && system.WorldOf( entity.GameObject ) == world )
				entities[entity.Number] = entity;
	}

	public IEnumerable<ScriptEntity> Entities => entities.Values.Select( x => x.ScriptIfMade ).Where( x => x is not null );

	/// <summary>
	/// A removed one has no handler any more (see <see cref="Doom3Entity.Remove"/>), so it has no number either. Players are
	/// numbered by their slot above every map's numbers (<see cref="Doom3PlayerScript.SaveNumberBase"/>).
	/// </summary>
	public int NumberOf( ScriptEntity entity ) =>
		entity.Handler is Doom3PlayerScript player ? Doom3PlayerScript.SaveNumberBase + player.Slot
		: entity.Handler is Doom3Entity owner && entities.GetValueOrDefault( owner.Number ) == owner ? owner.Number : -1;

	public bool LeavesOut( ScriptEntity entity ) => entity?.Handler is Doom3Entity owner && Doom3Spawner.IsOwn( owner );

	public ScriptEntity FindEntity( int number )
	{
		if ( number > Doom3PlayerScript.SaveNumberBase )
			return system.Players.FromSave( number );
		if ( entities.GetValueOrDefault( number ) is not { } entity )
			return null;
		// A disabled one isn't there to scripts (Doom3Entity.OnDisabled), which one made only now hasn't been told.
		if ( entity.ScriptIfMade is null && !entity.Active )
			entity.Script.IsRemoved = true;
		return entity.Script;
	}

	public int NumberOfOwner( object owner ) => owner == world ? world.Number : -1;

	public object FindOwner( int number ) => number == world.Number ? world : null;

	public bool KnowsPosted( string name ) => Doom3PostedEvents.Knows( name );
}
