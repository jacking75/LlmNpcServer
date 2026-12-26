namespace Npc.Host.World;

/// <summary>사람이 시계를 세워 둔 동안의 일.</summary>
internal sealed partial class StandaloneWorld
{
    /// <summary>
    /// 줄 선 질문에 전부 답한다. 틱이 가지 않으면 틱 끝도 오지 않아 화면이 영영 기다린다.
    /// 틱을 미는 스레드에서만 부른다. 세계가 서 있으므로 늦출 것이 없다.
    /// </summary>
    public void AnswerWaiting()
    {
        while (_questions.TryDequeue(out Action? question))
        {
            question();
        }
    }
}
