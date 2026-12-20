using System.Globalization;
using IdTech4.Formats;

namespace IdTech4.Gui;

public enum GuiVariableKind { Number, Vector, Text }

/// <summary>
/// A window's variable: a property such as <c>rect</c> or <c>matcolor</c>, or one the GUI declares. It's a number,
/// a vector of up to four, or text. Each part can be bound to an expression that's worked out each frame, or the
/// whole of it can follow another variable (<c>matcolor "$flicker"</c>, <c>text "gui::gui_parm1"</c>). A transition,
/// which the window whose script started it runs (<see cref="GuiWindow"/>), moves it from one value to another over time.
/// </summary>
public sealed class GuiVariable
{
	public GuiVariableKind Kind { get; }
	readonly float[] values;
	string text;
	GuiExpression[] bindings;
	/// <summary>The variable it follows, or the state value's name when it follows the GUI's state.</summary>
	GuiVariable link;
	string stateLink;

	/// <summary>Whether a script has set or moved it, and the variable it was set to follow, if it was.</summary>
	bool changed;
	string followed;

	public GuiVariable( GuiVariableKind kind, params float[] initial )
	{
		Kind = kind;
		values = new float[kind == GuiVariableKind.Vector ? 4 : 1];
		initial.AsSpan( 0, Math.Min( initial.Length, values.Length ) ).CopyTo( values );
	}

	public GuiVariable( string initial ) : this( GuiVariableKind.Text ) => text = initial ?? "";

	public int Parts => values.Length;

	/// <summary>Whether it changes by itself, so has to be worked out again each frame.</summary>
	public bool IsDynamic => bindings is not null || link is not null || stateLink is not null;

	public float this[int part] => Read( null, part );

	/// <summary>A part as a number. Text is read as a number, as the game reads its state.</summary>
	public float Read( GuiInstance gui, int part )
	{
		if ( link is not null )
			return link.Read( gui, part );
		if ( stateLink is not null && gui is not null )
			return gui.State.Number( stateLink, part );
		if ( Kind == GuiVariableKind.Text )
		{
			textNumbers ??= ParseNumbers( text );
			return part < textNumbers.Length ? textNumbers[part] : 0;
		}
		return part < values.Length ? values[part] : 0;
	}

	/// <summary>Its text read as numbers, worked out when it's first read after the text changes.</summary>
	float[] textNumbers;

	/// <summary>Numbers split by spaces, commas or tabs; what isn't a number is 0.</summary>
	public static float[] ParseNumbers( string value )
	{
		if ( string.IsNullOrWhiteSpace( value ) )
			return [];
		var parts = value.Split( [' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries );
		var numbers = new float[parts.Length];
		for ( int i = 0; i < parts.Length; i++ )
			numbers[i] = Lexer.TryParse( parts[i], out float number ) ? number : 0;
		return numbers;
	}

	public string ReadText( GuiInstance gui )
	{
		if ( link is not null )
			return link.ReadText( gui );
		if ( stateLink is not null )
			return gui?.State.Get( stateLink ) ?? "";
		if ( Kind == GuiVariableKind.Text )
			return text;
		return values.Length == 1
			? values[0].ToString( CultureInfo.InvariantCulture )
			: string.Join( ' ', values.Select( x => x.ToString( CultureInfo.InvariantCulture ) ) );
	}

	static float ParsePart( string value, int part )
	{
		var numbers = ParseNumbers( value );
		return part < numbers.Length ? numbers[part] : 0;
	}

	/// <summary>Gives it the value a property was given in the file.</summary>
	public void Assign( GuiValue value, GuiInstance gui, GuiWindow window )
	{
		Clear();
		if ( Kind == GuiVariableKind.Text )
		{
			var written = value.Text ?? (value.Parts.Length == 1 && value.Parts[0] is GuiExpression.Constant c ? c.Value.ToString( CultureInfo.InvariantCulture ) : "");
			// Text that names a variable follows it (text "gui::gui_parm1").
			if ( written.Contains( "::", StringComparison.Ordinal ) || written.StartsWith( '$' ) )
				Follow( GuiRef.Parse( written ), gui, window );
			else
			{
				text = written;
				textNumbers = null;
			}
			return;
		}

		// A vector given as one other variable follows that variable (matcolor "$flicker").
		if ( Kind == GuiVariableKind.Vector && value.Parts.Length == 1 && value.Parts[0] is GuiExpression.Variable whole )
		{
			Follow( whole.Ref, gui, window );
			return;
		}

		for ( int i = 0; i < values.Length && i < value.Parts.Length; i++ )
		{
			var part = value.Parts[i];
			if ( part is GuiExpression.Constant constant )
			{
				values[i] = constant.Value;
				continue;
			}
			bindings ??= new GuiExpression[values.Length];
			bindings[i] = part;
		}
	}

	void Follow( GuiRef target, GuiInstance gui, GuiWindow window )
	{
		if ( target.IsState )
			stateLink = target.Name;
		else if ( gui?.Find( window, target ) is { } found && found != this )
			link = found;
	}

	/// <summary>
	/// What a script's <c>set</c> does: the value replaces what it was bound to or followed. A value with a
	/// <c>$</c> in front (or <c>gui::</c>) makes it follow that variable instead.
	/// </summary>
	public void Set( string value, GuiInstance gui, GuiWindow window )
	{
		value = (value ?? "").Trim();
		Clear();
		changed = true;
		followed = null;
		if ( value.StartsWith( '$' ) || value.StartsWith( "gui::", StringComparison.OrdinalIgnoreCase ) )
		{
			Follow( GuiRef.Parse( value ), gui, window );
			if ( link is not null || stateLink is not null )
			{
				followed = value;
				return;
			}
		}
		if ( Kind == GuiVariableKind.Text )
		{
			if ( value != text )
			{
				text = value;
				textNumbers = null;
			}
			return;
		}
		var numbers = ParseNumbers( value );
		for ( int i = 0; i < values.Length; i++ )
			values[i] = i < numbers.Length ? numbers[i] : 0;
	}

	/// <summary>
	/// Readies it for a transition from one value to another (each as text, as scripts give them), and gives them as
	/// numbers; null for text, which doesn't move.
	/// </summary>
	internal (float[] From, float[] To)? StartTransition( string from, string to, GuiInstance gui, GuiWindow window )
	{
		if ( Kind == GuiVariableKind.Text )
			return null;
		float[] Values( string text )
		{
			text = (text ?? "").Trim();
			var parsed = new float[values.Length];
			if ( text.StartsWith( '$' ) && gui?.Find( window, GuiRef.Parse( text ) ) is { } other )
			{
				for ( int i = 0; i < parsed.Length; i++ ) parsed[i] = other.Read( gui, i );
				return parsed;
			}
			for ( int i = 0; i < parsed.Length; i++ ) parsed[i] = ParsePart( text, i );
			return parsed;
		}
		var start = Values( from );
		var end = Values( to );
		// It keeps the value it has until the next tick works the transition out: dhewm3 shows the old value, not
		// "from", on the tick a transition starts (comm1.gui's logo at 16, 816 and 1696 ms).
		var current = new float[values.Length];
		for ( int i = 0; i < current.Length; i++ )
			current[i] = Read( gui, i );
		Clear();
		changed = true;
		followed = null;
		current.CopyTo( values, 0 );
		return (start, end);
	}

	/// <summary>For a save: what <see cref="Set"/> makes it this again with, or null while it's as the file has it.</summary>
	internal string Saved( GuiInstance gui ) => changed ? followed ?? ReadText( gui ) : null;

	/// <summary>Puts it <paramref name="fraction"/> of the way through a transition.</summary>
	internal void MoveBetween( float[] from, float[] to, float fraction )
	{
		for ( int i = 0; i < values.Length; i++ )
			values[i] = from[i] + (to[i] - from[i]) * fraction;
	}

	/// <summary>
	/// What the game does to a variable as an expression of its window names it bare while the file is read: it's
	/// 0 from then on until something gives it a value. Only numbers were checked with dhewm3, so text is left as it
	/// is, and so is one that's bound or follows another (which writes over it each frame anyway; not checked).
	/// </summary>
	public void Reset()
	{
		if ( Kind == GuiVariableKind.Text || IsDynamic )
			return;
		Array.Clear( values );
	}

	void Clear()
	{
		bindings = null;
		link = null;
		stateLink = null;
	}

	/// <summary>Works out what it's bound to, at the GUI's time.</summary>
	public void Update( GuiInstance gui, GuiWindow window, float now )
	{
		if ( bindings is not null )
		{
			for ( int i = 0; i < bindings.Length; i++ )
			{
				if ( bindings[i] is { } binding )
					values[i] = binding.Evaluate( window );
			}
		}
	}

	/// <summary>
	/// How far along a transition with acceleration and deceleration is, as parts of its time spent speeding up and
	/// slowing down, with the speed steady between. Plain linear when both are 0.
	/// </summary>
	internal static float Ease( float t, float accel, float decel )
	{
		accel = Math.Clamp( accel, 0, 1 );
		decel = Math.Clamp( decel, 0, 1 - accel );
		if ( accel <= 0 && decel <= 0 )
			return t;
		// Top speed v so that the whole distance is 1: v * (1 - accel/2 - decel/2) = 1.
		float speed = 1 / (1 - accel * 0.5f - decel * 0.5f);
		if ( t < accel )
			return 0.5f * speed * t * t / accel;
		float afterAccel = 0.5f * speed * accel;
		if ( t <= 1 - decel )
			return afterAccel + speed * (t - accel);
		float intoDecel = t - (1 - decel);
		return afterAccel + speed * (1 - decel - accel) + speed * intoDecel - 0.5f * speed * intoDecel * intoDecel / decel;
	}
}
