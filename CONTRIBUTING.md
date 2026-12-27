# 기여 안내

구현·테스트·문서의 단일 규칙은 [AGENTS.md](AGENTS.md)에 있다. 작업별 파일 표는 [압축 컨텍스트 §4](docs/index.html#manual-context)에 있다. 여기에는 규칙을 복사해 두지 않는다. 콘텐츠 변경에는 [마스터데이터 레퍼런스](docs/index.html#reference_masterdata)와 [Studio 설명서](docs/index.html#npc_studio_manual)를 함께 본다.

처음 환경을 확인하려면 `dotnet build -c Release`, `dotnet run --project src/Npc.Host -- doctor`, `dotnet run --project tools/Npc.Cli -- validate`를 실행한다. 변경 범위에 맞는 테스트와 레퍼런스 문서를 같은 변경에 넣는다.

## 통합 안내서 편집

`docs/index.html`의 개발·운영 본문은 파일 끝에 있는 `<script type="text/markdown" id="source-…">` 원문에서 만든다.
직접 편집할 때는 원하는 절의 원문만 고친다. 새 절을 추가할 때는 `tools/render_docs.py`의 `TOPICS`에 식별자와 목차 이름도 등록한다.
다른 안내서 본문과 스타일은 HTML에서 직접 편집한다. 개념 지도는 빌드할 때 CLI와 Studio에 들어간다.

Python 3.10 이상에서 아래 명령으로 본문을 갱신하고 다시 확인한다. 안내서를 열거나 서버를 빌드할 때는 Python이 필요 없다.

```powershell
python -m pip install markdown-it-py==4.0.0
python tools/render_docs.py
python tools/render_docs.py --check
```

검증 오류·세계 진단·호스트 옵션·와이어 배치·게임 서버 적합성 보고서는 코드가 생성한다.
원천을 바꾼 뒤 해당 로컬 테스트를 실행하면 차이가 있는 절을 `artifacts/docs/`에 내보내고 실패한다.
변경 내용을 검토하고 테스트 메시지의 `python tools/render_docs.py --update <절 이름>`을 실행한 뒤 다시 검사한다.
재계획 가중치 보고서도 검토 후 `--update manual-w10-weights`로 반영할 수 있다.
