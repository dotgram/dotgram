namespace LayoutProbe;

/// <summary>The smallest check of the scoping idiom: a counter kept by guards, put back on every way out.</summary>
public sealed class Toy
{
	public int Depth;
	public int Pushes;
	public int Aborts;
	public int Leaves;

	readonly Stack<int> _marks = new();
	readonly Stack<int> _at    = new();

	public bool Enter(int at)
	{
		_marks.Push(Depth);
		_at.Push(at);

		return true;
	}

	public bool Leave()
	{
		Depth = _marks.Pop();
		_at.Pop();
		Leaves++;

		return true;
	}

	public bool Abort(int at)
	{
		if (_at.Count > 0 && _at.Peek() == at)
		{
			Depth = _marks.Pop();
			_at.Pop();
			Aborts++;
		}

		return false;
	}

	public bool Push()
	{
		Depth++;
		Pushes++;

		return true;
	}

	public bool At(int depth)
	{
		return Depth == depth;
	}

	public int Open => _marks.Count;
}
