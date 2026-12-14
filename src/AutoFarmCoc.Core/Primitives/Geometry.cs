namespace AutoFarmCoc.Core.Primitives;

public readonly record struct Point2D(int X, int Y);

public readonly record struct Rect2D(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public Point2D Center => new(X + (Width / 2), Y + (Height / 2));

    public bool Contains(Point2D point) =>
        point.X >= X && point.X < Right &&
        point.Y >= Y && point.Y < Bottom;
}
