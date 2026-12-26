# 빠른 시작 — 내 마을 만들기

> 상태: **초안.** 명령을 구현하는 중이다. 출력 예시는 구현이 끝난 뒤 실제 출력으로 채운다.

필요한 것은 배포 zip 하나다. API 키, 별도 데이터베이스, .NET SDK 가 필요 없다. 다섯 가지 개념은 [개념 지도](CONCEPTS.md) 한 장에 있다.

1. **본다.** `npc demo` — 준비된 마을이 바로 돌고 지도 주소가 나온다. 마을은 `npc-demo` 폴더에 남아 그대로 고쳐 쓸 수 있다.
2. **만든다.** `npc world init MyVillage --preset village`
3. **고친다.** `MyVillage/world.json` 하나만 고친다.
4. **확인한다.** `npc world validate MyVillage` — 틀린 곳의 위치와 고치는 법이 나온다.
5. **돌린다.** `npc world build MyVillage` 다음 `npc world run MyVillage`
6. **예상하고 견준다.** `npc world forecast` · `preview` · `compare`

화면으로 하려면 `Npc.Studio --world MyVillage` 를 띄운다. 2~5 를 한곳에서 하고, 명령과 같은 답을 낸다. [Studio 설명서](../npc_studio_manual.html)
