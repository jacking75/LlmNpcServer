# /// script
# requires-python = ">=3.10"
# dependencies = ["markdown-it-py==4.0.0"]
# ///
"""docs/index.html 안의 원문으로 정적 본문을 갱신한다. 읽기와 서버 빌드에는 Python이 필요 없다."""

import argparse
import re
from html import escape
from pathlib import Path
from urllib.parse import unquote

from markdown_it import MarkdownIt

ROOT = Path(__file__).resolve().parents[1]
INDEX = ROOT / "docs/index.html"
START, END = "<!-- MANUAL:START -->", "<!-- MANUAL:END -->"
SOURCE = re.compile(r'<script type="text/markdown" id="source-([a-z0-9-]+)">\n(.*?)</script>', re.S)
TOPICS = [
    ("manual-readme", "시작과 도입", "문서 지도"),
    ("manual-quickstart", "시작과 도입", "마을 만들기"),
    ("manual-concepts", "시작과 도입", "개념 지도"),
    ("manual-adoption", "시작과 도입", "도입 가이드"),
    ("manual-glossary", "시작과 도입", "용어 사전"),
    ("manual-developer", "세계 설계와 연동", "게임에 연결"),
    ("manual-migration", "세계 설계와 연동", "v1에서 v2로"),
    ("manual-design", "세계 설계와 연동", "설계 계약"),
    ("manual-world-storage", "세계 설계와 연동", "저장과 복구"),
    ("manual-layout-v2", "세계 설계와 연동", "와이어 배치"),
    ("manual-operations", "운영과 검증", "배포와 운영"),
    ("manual-host-options", "운영과 검증", "서버 실행 옵션"),
    ("manual-validation", "운영과 검증", "검증 오류 V"),
    ("manual-diagnostics", "운영과 검증", "세계 진단 W"),
    ("manual-conformance-testbed", "운영과 검증", "게임 서버 적합성"),
    ("manual-w10-weights", "운영과 검증", "재계획 가중치 실험"),
    ("manual-llm", "모델과 개발 도구", "LLM 연결"),
    ("manual-prompts", "모델과 개발 도구", "요청 템플릿"),
    ("manual-context", "모델과 개발 도구", "작업별 코드 위치"),
    ("manual-antipatterns", "모델과 개발 도구", "자주 하는 실수"),
    ("manual-skill", "모델과 개발 도구", "개발 에이전트 설정"),
    ("recipe-build-world", "작업별 실습", "세계 만들기"),
    ("recipe-add-archetype", "작업별 실습", "직업 추가"),
    ("recipe-add-item-poi", "작업별 실습", "아이템과 장소"),
    ("recipe-add-action", "작업별 실습", "액션 추가"),
    ("recipe-add-interrupt", "작업별 실습", "인터럽트 추가"),
    ("recipe-write-fallback-plan", "작업별 실습", "폴백 플랜 작성"),
    ("recipe-write-scenario", "작업별 실습", "시나리오 작성"),
    ("recipe-prebake-and-review", "작업별 실습", "플랜 생성과 검수"),
    ("recipe-connect-game-server", "작업별 실습", "게임 서버 붙이기"),
    ("recipe-diagnose-validation", "작업별 실습", "검증 실패 진단"),
    ("recipe-diagnose-npc", "작업별 실습", "NPC 행동 추적"),
    ("recipe-operate", "작업별 실습", "운영 점검"),
    ("manual-threat-model", "보안과 라이선스", "위협 모델"),
    ("manual-secrets", "보안과 라이선스", "비밀값 관리"),
    ("manual-privacy", "보안과 라이선스", "개인정보"),
    ("manual-dotllm", "보안과 라이선스", "dotLLM 배포"),
    ("manual-models", "보안과 라이선스", "모델 약관"),
]
MD = MarkdownIt("commonmark", {"html": False}).enable(["table", "strikethrough"])


def article(key, group, label, source):
    """절마다 고유한 링크를 만들고, 표와 코드 블록은 좁은 화면에서도 읽을 수 있게 한다."""
    if source.startswith("---\nname:"):
        meta, source = source[4:].split("\n---\n", 1)
        source = source.rstrip() + "\n\n```yaml\n" + meta + "\n```\n"
    # 옵션의 대안 구분자(예: dev|service)가 표의 다음 셀로 해석되지 않게 한다.
    def table_line(match):
        return re.sub(r"`[^`\n]+`", lambda m: re.sub(r"(?<!\\)\|", r"\\|", m[0]), match[0])

    source = re.sub(r"^\|[^\n]+", table_line, source, flags=re.M)
    # 인용 부호 뒤에 조사가 붙어도 강조가 적용되도록 인용 부호를 강조 구문 밖에 둔다.
    source = re.sub(r"\*\*“([^”\n]+)”\*\*(?=[가-힣])", r"“**\1**”", source)
    tokens = MD.parse(source)
    links, anchors = [], set()
    for i, token in enumerate(tokens):
        if token.type == "heading_open":
            level = int(token.tag[1:])
            title = tokens[i + 1].content.replace("`", "").replace("**", "")
            slug = re.sub(r"[^\w -]", "", title.lower()).replace(" ", "-")
            anchor = f"{key}--{slug}"
            while anchor in anchors:
                anchor += "-1"
            anchors.add(anchor)
            token.attrSet("id", anchor)
            if level == 2:
                links.append(f'<a href="#{anchor}">{escape(title)}</a>')
        if token.type in ("heading_open", "heading_close"):
            token.tag = "h" + str(min(6, int(token.tag[1:]) + 1))
        for item in token.children or []:
            if item.type == "link_open":
                href = item.attrGet("href")
                if href.startswith("#"):
                    item.attrSet("href", unquote(href))
    content = MD.renderer.render(tokens, MD.options, {})
    content = content.replace("<table>", '<div class="table-scroll"><table>').replace("</table>", "</table></div>")
    content = content.replace("<pre>", '<div class="snippet"><pre>').replace("</pre>", "</pre></div>")
    # 오류 코드와 서버 옵션은 검색 결과에서 표의 행까지 바로 이동할 수 있다.
    if key in ("manual-diagnostics", "manual-validation", "manual-host-options"):
        def row(match):
            text = re.sub(r"<[^>]+>", "", match[1]).strip()
            slug = re.sub(r"[^a-z0-9.-]+", "-", text.lower()).strip("-")
            anchor = key + "-" + slug
            while anchor in anchors:
                anchor += "-1"
            anchors.add(anchor)
            return f'<tr id="{anchor}">\n<td>{match[1]}</td>'

        content = re.sub(r"<tr>\s*<td>(.*?)</td>", row, content)
    if len(links) >= 3:
        nav = '<details class="outline"><summary>이 문서의 목차</summary>' + "".join(links) + "</details>"
        content = content.replace("</h2>", "</h2>\n" + nav, 1)
    return (f'<article class="chapter" id="{key}" data-name="{label}">\n'
            f'<div class="chapter-line"><span>{group}</span><a href="#{key}" aria-label="{label} 주소">이 절 링크</a></div>\n'
            + content + '</article>')


def render(html, updates):
    sources = dict(SOURCE.findall(html))
    if set(sources) != {row[0] for row in TOPICS} or len(SOURCE.findall(html)) != len(TOPICS):
        raise ValueError("원문과 목차가 다르거나 중복된 절이 있습니다.")
    for key in updates:
        source = (ROOT / "artifacts/docs" / f"{key}.md").read_text(encoding="utf-8-sig")
        if "</script" in source.lower() or not source.startswith("# "):
            raise ValueError(f"{key} 원문이 올바르지 않습니다.")
        sources[key] = source
    html = SOURCE.sub(lambda m: m[0][:m.start(2)-m.start()] + sources[m[1]] + "</script>", html)
    nav, sections = [], []
    previous = None
    for key, group, label in TOPICS:
        if previous != group:
            nav.append(f"<strong>{group}</strong>")
            previous = group
        if key == "recipe-build-world":
            sections.append('<h2 id="recipes">작업별 실습</h2>')
        nav.append(f'<a href="#{key}">{label}</a>')
        sections.append(article(key, group, label, sources[key]))
    body = "\n".join([
        '<div class="volume" id="manual"><div class="manual-layout">',
        '<nav class="manual-side" aria-label="개발과 운영 목차">',
        '<a class="manual-title" href="#manual">개발과 운영</a>', *nav, '</nav>',
        '<div class="manual-main"><div class="manual-intro">',
        '<h1>개발과 운영</h1><p>마을을 만드는 첫 실습부터 게임 연동, 성능 검증과 배포까지 작업 순서에 맞게 찾아보세요.</p></div>',
        '<select aria-label="개발과 운영 문서 선택"><option value="#manual">목차에서 이동</option>',
        *(f'<option value="#{key}">{group} · {label}</option>' for key, group, label in TOPICS),
        '</select>', *sections, '</div></div></div>',
    ])
    if html.count(START) != 1 or html.count(END) != 1 or html.index(END) < html.index(START):
        raise ValueError("통합 안내서의 본문 경계를 확인하세요.")
    return html.split(START)[0] + START + "\n" + body + "\n" + END + html.split(END)[1]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="본문이 낡았으면 변경 없이 실패")
    parser.add_argument("--update", nargs="+", default=[], choices=[row[0] for row in TOPICS],
                        help="검토한 artifacts/docs/<절 이름>.md로 해당 절의 원문을 교체")
    args = parser.parse_args()
    old = INDEX.read_text(encoding="utf-8")
    new = render(old, args.update)
    if old != new:
        if args.check:
            raise SystemExit("본문이 낡았습니다. python tools/render_docs.py 로 갱신하세요.")
        INDEX.write_text(new, encoding="utf-8", newline="\n")
    print(f"개발과 운영 {len(TOPICS)}개 문서 확인")
