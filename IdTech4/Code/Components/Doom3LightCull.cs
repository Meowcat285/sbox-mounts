using IdTech4.Formats;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// Leaves out of the main camera's view the map lights that can't light anything it sees, as Doom 3's renderer adds a light
/// to a view only through the areas the view reaches (Doom3.exe, cvars at their defaults: r_useLightPortalFlow 1,
/// r_useLightCulling 3):
/// <list type="bullet">
/// <item>A light is linked to areas when it's made or moved (0x4cb721): its area is the one its light point (origin plus
/// <c>light_center</c>) is in, else the one its origin is in. A light that casts shadows and has a shadow model in the
/// <c>.proc</c> (<see cref="Proc.ShadowModels"/>) is flooded from there through the portals within its volume, doors or not
/// (0x4b89c0, <see cref="Doom3Areas.LightAreas"/>); any other is linked to every area its volume reaches in the area tree
/// (0x4afaa0, <see cref="Doom3Areas.AreasOfShape"/>).</item>
/// <item>As a view floods through the portals (<see cref="Doom3Areas"/>), the lights of each area it reaches are looked at
/// with the view's sides there (0x4b8ae0): a light that casts shadows is skipped when its area isn't joined to the camera's
/// through portals that aren't shut (0x4b8b2c–0x4b8b92: the view's connectedAreas, 0x4b75a0), and any light is skipped when
/// none of the faces of its volume that face the eye is left after clipping by the view's sides (0x4b7d80; all faces are
/// clipped here, which gives the same answer).</item>
/// </list>
/// A light left out gets <see cref="Tag"/>, which the main camera excludes: the engine then neither lights with it nor gives
/// it a shadow map in that view, and its own light (and so its shadow cache) is kept. Its state, which scripts change
/// (<see cref="Doom3Light"/> turns its <see cref="Light"/> on and off), is left alone, and every other view sees it: reflection
/// probes (which capture with their own exclude tags), other cameras. Each machine does this from its own camera; nothing is
/// sent.
/// <para>
/// Not left out: fog and blend lights (drawn by <see cref="Doom3FogLights"/> for every camera from one record), lights that
/// aren't the map's (fx, projectiles, weapons, the flashlight, s&amp;box's own), and a light with anything under it or drawn on
/// it (a tag reaches what's under it). A light comes back the frame it can be seen and goes out only after
/// <see cref="OffDelay"/> unseen; the view's sides are taken <see cref="Margin"/> looser; in the camera's own area its lights
/// are left to the engine's frustum test.
/// </para>
/// </summary>
public sealed class Doom3LightCull : GameObjectSystem<Doom3LightCull>, Doom3Areas.IVisitor
{
	/// <summary>What a light left out of the main camera's view is tagged with (the camera excludes it).</summary>
	public const string Tag = "doom3_light_culled";

	/// <summary>How far (units) outside the view's sides a light's volume may be and still be kept: screen shake moves the view drawn, not the camera.</summary>
	const float Margin = 16;

	/// <summary>How long (seconds) a light goes unseen before it's left out, so one at a portal's edge isn't switched every frame.</summary>
	const float OffDelay = 0.5f;

	/// <summary>The most points one face of a light's volume keeps (a square clipped by up to five planes has at most nine).</summary>
	const int MaxFacePoints = 32;

	static readonly ProfileScope ScopeCull = new( "Doom3LightCull.Cull" );
	static readonly ProfileScope ScopeShape = new( "Doom3LightCull.Shape" );

	/// <summary>Profiler scope for reading a light's keys for its shape (when it's first seen, and after setRadius or setShader).</summary>
	static readonly ProfileScope ScopeKeys = new( "Doom3LightCull.Keys" );

	public Doom3LightCull( Scene scene ) : base( scene )
	{
		// After the cameras are placed for the frame (Scene.UpdateCameraViews, before PreRender) and before it's drawn.
		Listen( Stage.FinishUpdate, 100, Cull, "Doom3LightCull" );
	}

	sealed class Entry
	{
		public Doom3Light State;
		public Light Engine;

		/// <summary>Whether it may be tagged: nothing under its object, nothing drawn on it.</summary>
		public bool Taggable;

		/// <summary>It has a record that follows it (the map gives one to a light that's bound to something), so it may move.</summary>
		public bool MayMove;

		public int ShapeVersion = int.MinValue;
		public Transform Placed;
		public bool Moved;

		/// <summary>Where its volume is about, from its object (worked out from its keys when first seen, as Doom3Light's record).</summary>
		public Vector3 LocalOrigin;
		public Rotation LocalTurn;
		public bool LocalKnown;

		/// <summary>Its volume's faces in the scene; none when it couldn't be worked out (then it's always kept).</summary>
		public Vector3[][] Faces = new Vector3[6][];
		public int[] FaceCounts = new int[6];
		public Vector3 Center;
		public float Radius;

		public int OriginArea = -1;
		public bool ConnectTest;
		public bool Flows;
		public int[] Areas = [];

		/// <summary>
		/// What its keys and material say, worked out again only when its shape version changes (a light bound to a mover moves
		/// every frame and is shaped again each time: Alpha Labs 1's epd_light1..4 and light_5366).
		/// </summary>
		public int KeysVersion = int.MinValue;
		public bool KeysValid;
		public LightPlanes LocalPlanes;
		public bool Shadowing, NoShadows, HasPrelight;

		/// <summary>Kept between shapings: its areas as found, and its volume's corners.</summary>
		public readonly List<int> Found = [];
		public Vector3[] Corners = new Vector3[6 * MaxFacePoints];
		public int[] LastAreas;

		public bool Culled;
		public RealTimeSince SinceSeen;
	}

	readonly List<Entry> entries = [];

	/// <summary>Lights whose volume couldn't be worked out: always kept.</summary>
	readonly List<int> always = [];

	bool[] lit = [];
	bool[] connected;
	List<int>[] areaLights = [];
	int setChangesAt = int.MinValue;
	Proc procAt;
	CameraComponent tagCamera;

	/// <summary>How many map lights it looks after, are left out now, and can't be tagged (for measuring).</summary>
	internal (int Lights, int Culled, int Untaggable, int Flowing, int NoArea) Counts
	{
		get
		{
			int culled = 0, untaggable = 0, flowing = 0, noArea = 0;
			foreach ( var e in entries )
			{
				if ( e.Culled ) culled++;
				if ( !e.Taggable ) untaggable++;
				if ( e.Flows ) flowing++;
				if ( e.OriginArea < 0 ) noArea++;
			}
			return (entries.Count, culled, untaggable, flowing, noArea);
		}
	}

	void Cull()
	{
		// Without a map the camera is another game's, which nothing here may change. Nor is an editor scene's: its excluded
		// tags are saved with the scene.
		if ( Scene.IsEditor || Doom3ScriptSystem.Get( Scene ) is not { HasWorld: true } || Doom3Areas.Get( Scene ) is not { HasMap: true } areas
			|| Scene.Camera is not { IsValid: true } camera )
		{
			Release();
			return;
		}
		if ( camera != tagCamera )
		{
			if ( tagCamera.IsValid() )
				tagCamera.RenderExcludeTags.Remove( Tag );
			tagCamera = camera;
			camera.RenderExcludeTags.Add( Tag );
		}

		using var _ = ScopeCull.Start();
		if ( setChangesAt != Doom3Light.SetChanges || procAt != areas.Proc )
			Gather( areas );

		bool changed = false;
		foreach ( var e in entries )
		{
			if ( !e.State.IsValid() || !e.Engine.IsValid() )
				continue;
			if ( e.ShapeVersion != e.State.ShapeVersion || e.MayMove && e.Engine.WorldTransform != e.Placed )
			{
				using ( ScopeShape.Start() )
					Shape( areas, e );
				changed = true;
			}
		}
		if ( changed )
		{
			Index( areas );
			areas.Invalidate();
		}
		areas.SetVisitor( camera, this );
		// Brings the camera's flood up to date, which tells this (Begin, Visit, End) whenever it's worked out again.
		areas.FloodStamp( camera );

		for ( int i = 0; i < entries.Count; i++ )
		{
			var e = entries[i];
			if ( !e.Engine.IsValid() )
				continue;
			bool keep = lit[i] || !e.Taggable || e.Engine.GameObject.Children.Count > 0;
			if ( keep )
			{
				e.SinceSeen = 0;
				if ( e.Culled )
					SetCulled( e, false );
			}
			else if ( !e.Culled && e.SinceSeen > OffDelay )
				SetCulled( e, true );
		}
	}

	/// <summary>The map went (or the camera did): the lights left out are put back, the camera gets its tags back and nothing of the map is kept.</summary>
	void Release()
	{
		if ( tagCamera is null && entries.Count == 0 )
			return;
		UncullAll();
		if ( tagCamera.IsValid() )
			tagCamera.RenderExcludeTags.Remove( Tag );
		tagCamera = null;
		Doom3Areas.Get( Scene )?.SetVisitor( null, null );
		entries.Clear();
		always.Clear();
		(lit, connected, areaLights) = ([], null, []);
		(setChangesAt, procAt) = (int.MinValue, null);
	}

	static void SetCulled( Entry e, bool culled )
	{
		e.Culled = culled;
		if ( culled )
			e.Engine.GameObject.Tags.Add( Tag );
		else
			e.Engine.GameObject.Tags.Remove( Tag );
	}

	void UncullAll()
	{
		foreach ( var e in entries )
			if ( e.Culled && e.Engine.IsValid() )
				SetCulled( e, false );
	}

	/// <summary>The scene's map lights, found again when lights come or go.</summary>
	void Gather( Doom3Areas areas )
	{
		using var _ = ProfileScope.Open( "Doom3LightCull.Gather" );
		UncullAll();
		setChangesAt = Doom3Light.SetChanges;
		procAt = areas.Proc;
		var old = entries.ToDictionary( x => x.State );
		entries.Clear();
		foreach ( var state in Scene.GetAllComponents<Doom3Light>() )
		{
			if ( state.IsVolume || state.Components.Get<Light>( FindMode.EverythingInSelf ) is not { } engine )
				continue;
			if ( !old.TryGetValue( state, out var e ) )
			{
				e = new Entry { State = state, Engine = engine };
				e.Taggable = engine.GameObject.Components.Get<Renderer>( FindMode.EverythingInSelf ) is null;
			}
			e.ShapeVersion = int.MinValue;
			e.KeysVersion = int.MinValue;
			entries.Add( e );
		}
		lit = new bool[entries.Count];
		Array.Fill( lit, true );
	}

	/// <summary>
	/// Its volume, areas and what the game asks of it, from its keys and where it is now. What comes from its keys and
	/// material is worked out again only when its shape version changed; a move only places it again, into buffers the entry
	/// keeps, so a light bound to a mover costs no allocation per frame.
	/// </summary>
	void Shape( Doom3Areas areas, Entry e )
	{
		e.ShapeVersion = e.State.ShapeVersion;
		var go = e.Engine.GameObject;
		e.Moved |= e.LocalKnown && go.WorldTransform != e.Placed;
		e.Placed = go.WorldTransform;
		e.Areas = null;
		e.FaceCounts.AsSpan().Clear();
		if ( e.KeysVersion != e.ShapeVersion || !e.LocalKnown )
			ReadKeys( areas, e, go );
		if ( !e.KeysValid )
			return;
		var worldOrigin = go.WorldTransform.PointToWorld( e.LocalOrigin );
		var worldTurn = go.WorldRotation * e.LocalTurn;
		var w = e.LocalPlanes.ToWorld( worldTurn, worldOrigin );
		// Inside is 0..1 in s, t (over q) and falloff: six half-spaces a·(x, 1) ≥ 0.
		Span<Vector4> halves = [w.S, w.Q - w.S, w.T, w.Q - w.T, w.Falloff, new Vector4( 0, 0, 0, 1 ) - w.Falloff];
		Span<Plane> volume = stackalloc Plane[6];
		int count = 0;
		foreach ( var h in halves )
		{
			var n = new Vector3( h.x, h.y, h.z );
			float length = n.Length;
			if ( length < 1e-9f )
				continue;
			volume[count++] = new Plane( n / length, -h.w / length );
		}
		volume = volume[..count];
		if ( !Faces( e, volume, worldOrigin ) )
			return;

		var point = go.WorldPosition;
		e.OriginArea = areas.AreaOf( point );
		if ( e.OriginArea < 0 )
			e.OriginArea = areas.AreaOf( worldOrigin );
		e.ConnectTest = e.Shadowing && !e.NoShadows && e.OriginArea >= 0;
		e.Flows = e.Shadowing && !e.Moved && e.OriginArea >= 0 && e.HasPrelight;

		// The game gives a flooded light whose points are both outside every area no areas (0x4b89d7), so it's never drawn;
		// here such a light, like one whose flood gave up, is linked by its volume instead, which keeps it more often.
		var found = e.Found;
		if ( !e.Flows || !areas.LightAreas( point, e.OriginArea, volume, found ) )
		{
			int corners = 0;
			for ( int f = 0; f < 6; f++ )
			{
				e.Faces[f].AsSpan( 0, e.FaceCounts[f] ).CopyTo( e.Corners.AsSpan( corners ) );
				corners += e.FaceCounts[f];
			}
			areas.AreasOfShape( e.Corners.AsSpan( 0, corners ), found );
		}
		// The same areas as last time keep their array (a light that moves within its areas, every frame)
		var kept = e.LastAreas;
		if ( kept is null || kept.Length != found.Count || !SameAreas( kept, found ) )
			kept = e.LastAreas = found.ToArray();
		e.Areas = kept;
	}

	static bool SameAreas( int[] kept, List<int> found )
	{
		for ( int i = 0; i < kept.Length; i++ )
			if ( kept[i] != found[i] )
				return false;
		return true;
	}

	/// <summary>
	/// What a light's keys and material give its shape (its place on its object, its planes in its own frame, whether it
	/// casts shadows, whether the map has a prelight shadow model for it); worked out when it's first shaped and again when
	/// its shape version changes (setRadius, setShader).
	/// </summary>
	static void ReadKeys( Doom3Areas areas, Entry e, GameObject go )
	{
		e.KeysVersion = e.ShapeVersion;
		e.KeysValid = false;
		var entity = e.State.Components.GetInAncestorsOrSelf<Doom3Entity>();
		if ( entity is null )
			return;
		using var _ = ScopeKeys.Start();
		var spawn = new MapEntity( new Dictionary<string, string>( entity.Keys, StringComparer.OrdinalIgnoreCase ) );
		// One that something moves has a record, made while it was where its keys put it, which it may not be any more.
		var record = go.Components.Get<Doom3LightRecord>( FindMode.EverythingInSelf );
		e.MayMove = record is not null;
		if ( !e.LocalKnown )
		{
			var (origin, rotation) = MapBuilder.LightPlacement( spawn );
			e.LocalOrigin = record?.Origin ?? go.WorldTransform.PointToLocal( origin );
			e.LocalTurn = record?.Turn ?? go.WorldRotation.Inverse * rotation;
			e.LocalKnown = true;
		}
		if ( e.State.IsProjected )
		{
			var target = spawn.Vector( "light_target" ) ?? Vector3.Forward;
			var end = spawn.Vector( "light_end" ) is { } en && !en.IsNearlyZero() ? en : target;
			e.LocalPlanes = LightPlanes.Projected( target, spawn.Vector( "light_right" ) ?? Vector3.Right, spawn.Vector( "light_up" ) ?? Vector3.Up, spawn.Vector( "light_start" ) ?? Vector3.Zero, end );
		}
		else
		{
			var size = e.State.RadiusOverride ?? spawn.Vector( "light_radius" ) ?? new Vector3( 300 );
			e.LocalPlanes = LightPlanes.Point( new Vector3( MathF.Max( MathF.Abs( size.x ), 1 ), MathF.Max( MathF.Abs( size.y ), 1 ), MathF.Max( MathF.Abs( size.z ), 1 ) ) );
		}
		var mount = entity.Game;
		var material = mount?.Decls.FindMaterial( string.IsNullOrEmpty( e.State.CurrentShader ) ? e.State.IsProjected ? "lights/defaultprojectedlight" : "lights/defaultpointlight" : e.State.CurrentShader );
		e.Shadowing = material?.IsShadowingLight ?? true;
		e.NoShadows = spawn.Bool( "noshadows" );
		var name = (entity.EntityName ?? "").ToLowerInvariant();
		e.HasPrelight = name.Length > 0 && areas.Proc is { } proc && proc.ShadowModels.Contains( $"_prelight_{name}" );
		e.KeysValid = true;
	}

	/// <summary>Its volume's faces from its planes (each a big square on its plane clipped by the others), its middle and reach.</summary>
	static bool Faces( Entry e, ReadOnlySpan<Plane> volume, Vector3 near )
	{
		if ( volume.Length < 4 )
			return false;
		Span<Vector3> a = stackalloc Vector3[MaxFacePoints], b = stackalloc Vector3[MaxFacePoints];
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		int total = 0;
		for ( int f = 0; f < volume.Length; f++ )
		{
			var plane = volume[f];
			var n = plane.Normal;
			var origin = near - n * plane.GetDistance( near );
			var u = Vector3.Cross( n, MathF.Abs( n.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
			var v = Vector3.Cross( n, u );
			const float Size = 131072;
			a[0] = origin + (u + v) * Size;
			a[1] = origin + (u - v) * Size;
			a[2] = origin - (u + v) * Size;
			a[3] = origin - (u - v) * Size;
			int count = 4;
			for ( int k = 0; k < volume.Length && count >= 3; k++ )
			{
				if ( k == f )
					continue;
				count = ClipInto( a, count, b, volume[k], 0.01f );
				b[..count].CopyTo( a );
			}
			if ( count < 3 )
				continue;
			// Into the entry's own buffer for the face, made once
			var face = e.Faces[f] ??= new Vector3[MaxFacePoints];
			a[..count].CopyTo( face );
			e.FaceCounts[f] = count;
			foreach ( var p in face.AsSpan( 0, count ) )
			{
				min = Vector3.Min( min, p );
				max = Vector3.Max( max, p );
			}
			total += count;
		}
		if ( total == 0 )
			return false;
		e.Center = (min + max) * 0.5f;
		e.Radius = (max - min).Length * 0.5f;
		return true;
	}

	/// <summary>Clips a winding (in <paramref name="from"/>) by a plane, keeping what's in front of it or within <paramref name="slack"/> behind, into <paramref name="to"/>.</summary>
	static int ClipInto( Span<Vector3> from, int count, Span<Vector3> to, Plane plane, float slack )
	{
		int kept = 0;
		for ( int p = 0; p < count && kept < to.Length - 1; p++ )
		{
			var x = from[p];
			var y = from[(p + 1) % count];
			float dx = plane.GetDistance( x ) + slack, dy = plane.GetDistance( y ) + slack;
			if ( dx >= 0 )
				to[kept++] = x;
			if ( dx >= 0 != dy >= 0 )
				to[kept++] = x + (y - x) * (dx / (dx - dy));
		}
		return kept;
	}

	/// <summary>Each area's lights.</summary>
	void Index( Doom3Areas areas )
	{
		int count = areas.AreaCount;
		if ( areaLights.Length != count )
			areaLights = new List<int>[count];
		foreach ( var list in areaLights )
			list?.Clear();
		always.Clear();
		for ( int i = 0; i < entries.Count; i++ )
		{
			if ( entries[i].Areas is not { } found )
			{
				always.Add( i );
				continue;
			}
			foreach ( var area in found )
				if ( (uint)area < (uint)count )
					(areaLights[area] ??= []).Add( i );
		}
	}

	void Doom3Areas.IVisitor.Begin( bool[] connectedAreas )
	{
		if ( lit.Length != entries.Count )
			lit = new bool[entries.Count];
		Array.Clear( lit );
		connected = connectedAreas;
		foreach ( var i in always )
			lit[i] = true;
	}

	void Doom3Areas.IVisitor.Visit( int area, Plane[] sides, int count )
	{
		if ( (uint)area >= (uint)areaLights.Length || areaLights[area] is not { } list )
			return;
		foreach ( var i in list )
		{
			if ( lit[i] )
				continue;
			var e = entries[i];
			if ( e.ConnectTest && connected is not null && (uint)e.OriginArea < (uint)connected.Length && !connected[e.OriginArea] )
				continue;
			if ( Touches( e, sides, count ) )
				lit[i] = true;
		}
	}

	void Doom3Areas.IVisitor.End( bool all )
	{
		if ( all )
			Array.Fill( lit, true );
	}

	readonly Vector3[] clipA = new Vector3[64], clipB = new Vector3[64];

	/// <summary>Whether any of a light's faces is left after clipping by the view's sides (taken <see cref="Margin"/> looser).</summary>
	bool Touches( Entry e, Plane[] sides, int count )
	{
		if ( count == 0 )
			return true;
		bool inside = true;
		for ( int k = 0; k < count; k++ )
		{
			float d = sides[k].GetDistance( e.Center );
			if ( d < -(e.Radius + Margin) )
				return false;
			if ( d < e.Radius )
				inside = false;
		}
		if ( inside )
			return true;
		for ( int f = 0; f < 6; f++ )
		{
			int n = e.FaceCounts[f];
			if ( n < 3 )
				continue;
			Span<Vector3> a = clipA, b = clipB;
			e.Faces[f].AsSpan( 0, n ).CopyTo( a );
			for ( int k = 0; k < count && n > 0; k++ )
			{
				n = ClipInto( a, n, b, sides[k], Margin );
				var t = a;
				a = b;
				b = t;
			}
			if ( n > 0 )
				return true;
		}
		return false;
	}
}
