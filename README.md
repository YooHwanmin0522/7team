# 2인 협동 미로 탈출 (MazeEscape / 7team)

- GitHub: https://github.com/유환민/7team

## 게임 소개 및 조작법
두 플레이어가 서로 다른 출발점에서 시작해 장애물을 피하고 코인을 모은 뒤, 둘 다 종점에 도착하면 클리어하는 2인 협동 미로 탈출 게임입니다.
- 한 명이라도 사망하면 둘 다 새로운 랜덤 출발점에서 다시 시작합니다.
- 조작: `WASD` (키 입력 한 번에 한 칸 이동, 이동 입력 최소 간격 50ms, 사망 후 0.7초 입력 무시).
- 기획서: `docs/GAME_DESIGN.md`

## 실행 방법
사전 준비: Windows, .NET 8 SDK 이상(또는 Visual Studio 2022), 첫 빌드 시 NuGet 패키지 다운로드용 인터넷 연결.

1. **DB 실행:** MySQL(`localhost:3306`), Redis(`127.0.0.1:6379`), MongoDB(`127.0.0.1:27017`)를 실행합니다.
   - Docker 사용 시: `docker compose up -d`
2. **DB 설정:** `GameServer/dbsettings.json`에서 `localhost` 연결 및 비밀번호(`Password=`)를 로컬 환경에 맞게 확인합니다. (GitHub 클론 시 `dbsettings.example.json`을 복사해 `dbsettings.json` 생성)
3. **스키마 생성:** DB 이름 `maze`에 `sql/schema.sql`을 실행해 테이블을 생성합니다. (서버 실행 시 자동 실행 지원)
4. **서버 실행:** `dotnet run --project GameServer` 실행 후 `미로 탈출 서버 시작` 로그 확인
5. **클라이언트 실행(2개):** 터미널 2개를 열어 각각 `dotnet run --project Client` 실행
   - Visual Studio 사용 시: `MazeEscape.sln`에서 `GameServer`, `Client` 시작 프로젝트 설정 후 두 번째 클라이언트는 `Client` 우클릭 → `디버그` → `새 인스턴스 시작`
6. **플레이:** 각자 닉네임 입력 → 한 명은 **방 만들기**, 다른 한 명은 6자리 **입장 코드**로 입장 후 시작
   - 외부 PC 접속 시: "서버 주소"에 서버 PC IP를 넣고 방화벽에서 TCP `7777` / UDP `7778` 포트 허용

> DB가 꺼져 있어도 기본 게임 플레이는 가능하며, 기록은 서버 메모리에만 유지됩니다.

## 배운 내용 사용처
| No. | 배운 내용 | 적용 위치 / 구현 내역 |
|---|---|---|
| 1 | TCP, 길이 머리말 패킷, async 다중 접속 | `Shared/Wire.cs`, `GameServer/GameHost.cs` (`[본문 길이 4바이트, 리틀 엔디언][JSON]`) |
| 2 | UDP 위치 동기화, 보간 | `GameHost.UdpLoopAsync`, `GameLogic.States`, `Client/GameState.Animate` (`MOVE\|...`, `STATE\|...`) |
| 3 | 서버 권위, 30Hz 틱 루프, 치팅 방어 | `GameServer/GameLogic.cs` (`Move`, `Step`), `GameHost.TickLoopAsync` (새 위치는 서버만 계산, 클라이언트 예측 미사용) |
| 4 | MySQL 설계, C# 연동, 트랜잭션, 저장 큐 | `sql/schema.sql`, `GameServer/Database.cs` (`SaveMySqlAsync`, `MatchEnded`) |
| 5 | Redis Sorted Set 랭킹, 캐시 | `GameServer/Database.cs` (`CacheAsync`, `RebuildRankCacheAsync`, `RankingAsync`) |
| 6 | MongoDB 판 로그 | `GameServer/Database.cs` (`SaveLogAsync`, `RecentLogsAsync`) |

## 기획서와 다르거나 덧붙인 점
- UDP 주소 등록용으로 `MOVE|playerId|0|-` 패킷을 전송하며, TCP 접속과 동일한 IP일 때만 등록합니다.
- 비정상 종료 판을 `ABANDON`으로 정리하기 위해 판 시작 시 `matches` 행을 먼저 생성합니다.
- 추가 구현: 최근 판 기록 메시지(40/41), Redis 랭킹 캐시, MongoDB 판 로그, 닉네임 승인 시 스테이지 목록 전달, 이동 최소 간격 50ms 및 사망 후 0.7초 입력 무시.
