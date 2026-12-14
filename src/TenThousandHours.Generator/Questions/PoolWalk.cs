namespace TenThousandHours.Questions;

/// <summary>
/// The order in which a kind walks its pool. The pool has two parts: the subjects players know (<paramref name="common"/>,
/// the first ones) and the obscure ones after them. Every <see cref="Block"/> steps hold a fixed number of obscure turns,
/// normally one; each part is walked in its own order, so no subject comes back before the rest of its part was asked.
/// <para>
/// The step alone decides everything. Refusing obscure subjects at random would be simpler, but then a refused turn needs a
/// replacement that another turn asks too, and the "not again before the rest of the pool" guarantee is gone.
/// </para>
/// </summary>
internal sealed class PoolWalk
{
    /// <summary>"Obscure in about 1 of 15 questions" (T25).</summary>
    internal const int Block = 15;

    private readonly int _common;
    private readonly int _obscure;

    /// <summary>
    /// With at least 14 common subjects one turn in a block is obscure. With fewer, the obscure ones take the turns that
    /// would repeat a common subject within a block: three known items are not asked all day while thirty others wait.
    /// </summary>
    private readonly int _obscurePerBlock;

    public PoolWalk(int common, int obscure)
    {
        _obscurePerBlock = Math.Max(1, Block - common);
        // Never more often than in a plain walk through the whole pool, where every subject has the same chance.
        IsPlain = (long)obscure * Block <= (long)_obscurePerBlock * (common + obscure);
        (_common, _obscure) = IsPlain ? (common + obscure, 0) : (common, obscure);
    }

    /// <summary>The pool has so few obscure subjects (or only those) that it is walked as one part.</summary>
    public bool IsPlain { get; }

    public int Size => _common + _obscure;

    /// <param name="step">The running number of the kind's turn.</param>
    /// <param name="attempt">
    /// 0: the planned subject. 1 and up: the others, in another place of the pool, the common ones first; attempts 1 to
    /// <see cref="Size"/> are the whole pool.
    /// </param>
    /// <param name="kindIndex">
    /// Kinds of a group often share their subjects. They start apart, so they do not ask about one item in a row.
    /// </param>
    public int SubjectAt(long step, int attempt, int kindIndex, int kindCount)
    {
        var turn = step + (_obscure == 0 ? 0 : (long)Block * kindIndex / kindCount);
        var inBlock = turn % Block;
        var obscureBefore = _obscure == 0
            ? 0
            : turn / Block * _obscurePerBlock + inBlock * _obscurePerBlock / Block;
        var isObscure = _obscure > 0
            && (inBlock + 1) * _obscurePerBlock / Block > inBlock * _obscurePerBlock / Block;
        var common = (long)_common * kindIndex / kindCount + turn - obscureBefore;
        var obscure = (long)_obscure * kindIndex / kindCount + obscureBefore;
        if (attempt == 0)
        {
            return isObscure ? ObscureAt(obscure) : CommonAt(common);
        }

        return attempt <= _common
            ? CommonAt(common + _common / 2 + attempt)
            : ObscureAt(obscure + _obscure / 2 + attempt - _common);
    }

    private int CommonAt(long position) => (int)(position % _common);

    private int ObscureAt(long position) => _common + (int)(position % _obscure);
}
