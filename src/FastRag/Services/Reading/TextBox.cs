namespace FastRag.Services.Reading;

/// <summary>A piece of text and where it is on the page. Coordinates count from the top left, in any unit.</summary>
public sealed record TextBox(string Text, double Left, double Top, double Right, double Bottom)
{
    public double Height => Bottom - Top;
    public double MiddleX => (Left + Right) / 2;
    public double MiddleY => (Top + Bottom) / 2;
}
