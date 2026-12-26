namespace Npc.Sdk;

/// <summary>
/// 세계를 열지 못했거나 런타임이 멈췄다. 메시지가 무엇을 해야 하는지 말한다.
/// </summary>
public sealed class NpcWorldException : Exception
{
    /// <summary>만든다.</summary>
    /// <param name="message">무엇이 틀렸고 무엇을 하면 되는가.</param>
    /// <param name="inner">원인.</param>
    public NpcWorldException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
