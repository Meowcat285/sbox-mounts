using System.Text.Json.Nodes;
using Sandbox.UI;

namespace IdTech4.Mirror;

/// <summary>
/// A box the user drew on a pair's pictures, with its comment. In the pictures' own pixels (the capture's size), so
/// offline tools can use it; the two pictures line up within a pixel, so one box marks the same place on both.
/// </summary>
public sealed class MirrorRegion
{
	public float X, Y, Width, Height;
	public string Comment = "";
	/// <summary>Which picture the comment is about: <c>dhewm3</c>, <c>mount</c> or <c>both</c>.</summary>
	public string About = "both";
	/// <summary>Optionally one line of the known-deficiency list (its heading and label).</summary>
	public string KnownGroup, KnownLabel;

	public Rect Rect => new( X, Y, Width, Height );

	public JsonObject ToJson( int number, int imageWidth, int imageHeight ) => new()
	{
		["number"] = number,
		["x"] = MathF.Round( X, 1 ),
		["y"] = MathF.Round( Y, 1 ),
		["width"] = MathF.Round( Width, 1 ),
		["height"] = MathF.Round( Height, 1 ),
		["image_width"] = imageWidth,
		["image_height"] = imageHeight,
		["about"] = About,
		["comment"] = Comment.Trim(),
		["known_deficiency"] = KnownLabel is null ? null : new JsonObject { ["group"] = KnownGroup, ["label"] = KnownLabel },
	};

	public static MirrorRegion FromJson( JsonObject o ) => new()
	{
		X = (float?)o["x"] ?? 0,
		Y = (float?)o["y"] ?? 0,
		Width = (float?)o["width"] ?? 0,
		Height = (float?)o["height"] ?? 0,
		About = (string)o["about"] ?? "both",
		Comment = (string)o["comment"] ?? "",
		KnownGroup = (string)o["known_deficiency"]?["group"],
		KnownLabel = (string)o["known_deficiency"]?["label"],
	};

	/// <summary>
	/// A copy of a picture with the boxes and their numbers burned in, for looking at outside the form; the saved
	/// pictures themselves stay clean.
	/// </summary>
	public static byte[] Annotate( byte[] png, IReadOnlyList<MirrorRegion> regions )
	{
		var bitmap = Bitmap.CreateFromBytes( png );
		if ( bitmap is null )
			return null;
		float pen = MathF.Max( 2, bitmap.Width / 640f );
		bitmap.SetAntialias( true );
		for ( int i = 0; i < regions.Count; i++ )
		{
			var r = regions[i].Rect;
			bitmap.SetPen( Color.Black.WithAlpha( 0.8f ), pen + 2 );
			bitmap.DrawLines( [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft, r.TopLeft] );
			bitmap.SetPen( new Color( 1f, 0.85f, 0.1f ), pen );
			bitmap.DrawLines( [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft, r.TopLeft] );
			float size = MathF.Max( 14, bitmap.Height / 40f );
			var label = new Rect( r.Left, r.Top - size * 1.4f < 0 ? r.Top : r.Top - size * 1.4f, size * 2f, size * 1.4f );
			bitmap.SetFill( Color.Black.WithAlpha( 0.75f ) );
			bitmap.DrawRect( label );
			bitmap.DrawText( new TextRendering.Scope( $"{i + 1}", new Color( 1f, 0.85f, 0.1f ), size, "Roboto", 700 ), label, TextFlag.Center );
		}
		return bitmap.ToPng();
	}
}

/// <summary>
/// One of the form's pictures, with the user's boxes over it. Drag on the picture to draw a box; drag a box to move it,
/// its lower right corner to resize it; a click selects it. The same boxes show on every view of the pair.
/// </summary>
public sealed class MirrorPictureView : Panel
{
	[Parameter] public Doom3MirrorForm Form { get; set; }
	[Parameter] public Texture Picture { get; set; }

	readonly Image image;
	readonly List<Panel> boxes = [];
	readonly Panel preview;

	enum Drag { None, Draw, Move, Resize }
	Drag drag;
	Vector2 dragStart;
	Rect dragOriginal;
	int dragIndex = -1;

	/// <summary>Screen pixels from a box's lower right corner that grab it for resizing.</summary>
	const float ResizeHandle = 12;

	public MirrorPictureView()
	{
		AddClass( "picview" );
		image = AddChild<Image>( "pic" );
		preview = AddChild<Panel>( "region preview" );
	}

	/// <summary>Where the picture is drawn in this panel (object-fit: contain, centred), in this panel's pixels.</summary>
	Rect Drawn( out float scale )
	{
		var size = Box.Rect.Size;
		scale = 0;
		if ( !Picture.IsValid() || Picture.Width <= 0 || size.x <= 0 || size.y <= 0 )
			return default;
		scale = MathF.Min( size.x / Picture.Width, size.y / Picture.Height );
		var w = Picture.Width * scale;
		var h = Picture.Height * scale;
		return new Rect( (size.x - w) / 2, (size.y - h) / 2, w, h );
	}

	Vector2 ToImage( Vector2 local )
	{
		var drawn = Drawn( out var scale );
		if ( scale <= 0 )
			return default;
		var p = (local - drawn.Position) / scale;
		return new Vector2( Math.Clamp( p.x, 0, Picture.Width ), Math.Clamp( p.y, 0, Picture.Height ) );
	}

	public override void Tick()
	{
		base.Tick();
		image.Texture = Picture;
		if ( Form is null )
			return;
		if ( drag != Drag.None )
			UpdateDrag();
		Layout();
	}

	void Layout()
	{
		var regions = Form.Regions;
		while ( boxes.Count < regions.Count )
		{
			var box = AddChild<Panel>( "region" );
			box.AddChild<Label>( "number" );
			boxes.Add( box );
		}
		while ( boxes.Count > regions.Count )
		{
			boxes[^1].Delete( true );
			boxes.RemoveAt( boxes.Count - 1 );
		}
		var drawn = Drawn( out var scale );
		var size = Box.Rect.Size;
		bool visible = scale > 0 && size.x > 0 && size.y > 0;
		for ( int i = 0; i < regions.Count; i++ )
		{
			var box = boxes[i];
			Place( box, regions[i].Rect, visible, drawn, scale, size );
			box.SetClass( "selected", Form.Selected == i );
			((Label)box.Children.First()).Text = $"{i + 1}";
		}
		Place( preview, Form.DrawingPreview ?? default, visible && Form.DrawingPreview is not null, drawn, scale, size );
	}

	/// <summary>Puts a box over its place in the picture, in percent of this panel, so the screen panel's scaling doesn't matter.</summary>
	static void Place( Panel box, Rect r, bool visible, Rect drawn, float scale, Vector2 size )
	{
		box.Style.Display = visible ? DisplayMode.Flex : DisplayMode.None;
		if ( !visible )
			return;
		box.Style.Left = Length.Percent( (drawn.Left + r.Left * scale) / size.x * 100 );
		box.Style.Top = Length.Percent( (drawn.Top + r.Top * scale) / size.y * 100 );
		box.Style.Width = Length.Percent( r.Width * scale / size.x * 100 );
		box.Style.Height = Length.Percent( r.Height * scale / size.y * 100 );
	}

	protected override void OnMouseDown( MousePanelEvent e )
	{
		base.OnMouseDown( e );
		if ( e.MouseButton != MouseButtons.Left )
			return;
		PointerDown( MousePosition );
		e.StopPropagation();
	}

	/// <summary>The press, at a point in this panel's pixels (separate from the event, so it can be driven by a test).</summary>
	internal void PointerDown( Vector2 local )
	{
		if ( Form is null )
			return;
		pointer = local;
		var drawn = Drawn( out var scale );
		if ( scale <= 0 )
			return;
		var at = ToImage( local );
		dragStart = at;
		var regions = Form.Regions;
		// Topmost (last drawn) first.
		for ( int i = regions.Count - 1; i >= 0; i-- )
		{
			var r = regions[i].Rect;
			var corner = new Vector2( drawn.Left + r.Right * scale, drawn.Top + r.Bottom * scale );
			if ( (local - corner).Length <= ResizeHandle )
			{
				Begin( Drag.Resize, i, r );
				return;
			}
			if ( r.IsInside( at ) )
			{
				Begin( Drag.Move, i, r );
				return;
			}
		}
		Begin( Drag.Draw, -1, new Rect( at, 0 ) );
	}

	void Begin( Drag kind, int index, Rect original )
	{
		drag = kind;
		dragIndex = index;
		dragOriginal = original;
		Form.Select( index );
	}

	/// <summary>Where the pointer is, in this panel's pixels: the mouse, unless a test drives it.</summary>
	Vector2 pointer;
	/// <summary>Set by a test that drives the pointer itself (the real mouse can't reach a hidden desktop).</summary>
	internal bool Driven { get; set; }

	internal void PointerMove( Vector2 local )
	{
		pointer = local;
		if ( drag != Drag.None )
			UpdateDrag();
	}

	void UpdateDrag()
	{
		if ( !Driven )
			pointer = MousePosition;
		var at = ToImage( pointer );
		var regions = Form.Regions;
		var delta = at - dragStart;
		switch ( drag )
		{
			case Drag.Draw:
				break;
			case Drag.Move when dragIndex >= 0 && dragIndex < regions.Count:
				var r = regions[dragIndex];
				r.X = Math.Clamp( dragOriginal.Left + delta.x, 0, Picture.Width - r.Width );
				r.Y = Math.Clamp( dragOriginal.Top + delta.y, 0, Picture.Height - r.Height );
				break;
			case Drag.Resize when dragIndex >= 0 && dragIndex < regions.Count:
				var s = regions[dragIndex];
				s.Width = MathF.Max( 4, dragOriginal.Width + delta.x );
				s.Height = MathF.Max( 4, dragOriginal.Height + delta.y );
				break;
		}
		Form.DrawingPreview = drag == Drag.Draw ? Normalised( dragStart, at ) : null;
	}

	static Rect Normalised( Vector2 a, Vector2 b ) => new( MathF.Min( a.x, b.x ), MathF.Min( a.y, b.y ), MathF.Abs( a.x - b.x ), MathF.Abs( a.y - b.y ) );

	protected override void OnMouseUp( MousePanelEvent e )
	{
		base.OnMouseUp( e );
		PointerUp( MousePosition );
	}

	internal void PointerUp( Vector2 local )
	{
		if ( Form is null || drag == Drag.None )
			return;
		pointer = local;
		UpdateDrag();
		if ( drag == Drag.Draw )
		{
			var rect = Normalised( dragStart, ToImage( pointer ) );
			// A click without a drag only selects nothing; a box needs some size.
			if ( rect.Width >= 4 && rect.Height >= 4 )
				Form.AddRegion( rect );
			Form.DrawingPreview = null;
		}
		else
			Form.RegionsChanged();
		drag = Drag.None;
		dragIndex = -1;
	}
}
