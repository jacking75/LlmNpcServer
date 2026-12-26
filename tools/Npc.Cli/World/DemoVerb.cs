using Npc.WorldSpec;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc demo</c> — 준비된 마을을 만들고 띄우고 지도 주소를 알려 준다. 설치한 폴더에서 이 한 명령이면 된다.
/// API 키도 SDK 도 게임서버도 필요 없다.
///
/// 만든 마을은 보통 세계 폴더다. 구경한 뒤 그대로 고쳐 쓸 수 있고, 다시 부르면 있던 것을 덮지 않고 띄운다.
/// </summary>
internal static class DemoVerb
{
    /// <summary>마을을 만드는 자리. 지금 폴더 아래다.</summary>
    public const string DefaultFolder = "npc-demo";

    public static int Run(WorldContext context)
    {
        string directory = context.Positional.IsEmpty ? DefaultFolder : context.Positional[0];

        if (File.Exists(Path.Combine(directory, WorldFolder.SpecFile)))
        {
            context.Say($"있던 마을을 띄운다 — {Path.GetFullPath(directory)}");
        }
        else if (WorldScaffold.Create(directory, context.Option("--preset") ?? WorldPresets.Default, null, context.Diagnostics) is null)
        {
            return context.Complete(ok: false);
        }
        else
        {
            context.Say($"마을을 만들었다 — {Path.GetFullPath(directory)}");
        }

        context.Say("LLM 을 부르지 않는다. NPC 는 직업마다 적힌 하루(폴백 플랜)를 산다.");
        int code = RunVerb.Run(context, directory);

        if (code == Program.Ok)
        {
            context.Say($"다음: {Path.Combine(directory, WorldFolder.SpecFile)} 을 고치고 `npc world run {directory}` 로 다시 띄운다");
        }

        return code;
    }
}
