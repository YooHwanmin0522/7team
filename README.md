# 2인 협동 미로 탈출 (7team)

GitHub: (저장소 주소를 여기에 적기)

두 명이 서로 다른 출발점에서 시작해 장애물을 피하고 코인을 모은 뒤, 둘 다 종점에 도착하면 클리어합니다.
한 명이라도 죽으면 둘 다 새 랜덤 출발점에서 다시 시작합니다. 조작은 WASD, 키 한 번에 한 칸입니다.
기획서: `docs/GAME_DESIGN.md`

## 실행 순서
필요한 것: Windows, .NET 8 SDK 이상(또는 Visual Studio 2022). 첫 빌드 때 NuGet 패키지를 받으므로 인터넷이 필요합니다.

1. MySQL(localhost:3306), Redis(127.0.0.1:6379), MongoDB(127.0.0.1:27017)를 켭니다. (Docker: `docker compose up -d`)
2. `GameServer/dbsettings.json`의 `Password=`를 이 PC의 MySQL root 비밀번호로 바꿉니다.
   (GitHub에서 받았다면 `dbsettings.example.json`을 복사해 `dbsettings.json`으로 만듭니다.)
3. DB를 만듭니다. DB 이름은 `maze`, 테이블 생성 SQL은 `sql/schema.sql`입니다.
   MySQL Workbench에서 실행하거나, 그냥 서버를 켜면 서버가 이 파일을 실행합니다.
4. 서버: `dotnet run --project GameServer` — `미로 탈출 서버 시작`이 뜰 때까지 기다립니다.
5. 클라이언트 2개: 터미널 2개에서 각각 `dotnet run --project Client`
6. 각자 닉네임 입력 → 한 명은 **방 만들기**, 다른 한 명은 6자리 **입장 코드**로 입장 → 바로 시작합니다.

Visual Studio: `MazeEscape.sln`을 열고 GameServer, Client를 시작 프로젝트로 설정한 뒤, 두 번째 클라이언트는 Client 우클릭 → 디버그 → 새 인스턴스 시작.
다른 PC에서 접속할 때는 "서버 주소"에 서버 PC의 IP를 넣고 방화벽에서 TCP 7777 / UDP 7778을 허용합니다.

DB가 꺼져 있어도 게임은 되며, 기록은 서버 메모리에만 남습니다.

## 배운 내용 사용처
| No. | 배운 내용 | 코드 위치 |
|---|---|---|
| 1 | TCP, 길이 머리말 패킷, async 다중 접속 | `Shared/Wire.cs`, `GameServer/GameHost.cs` |
| 2 | UDP 위치 동기화, 보간 | `GameHost.UdpLoopAsync`, `GameLogic.States`, `Client/GameState.Animate` |
| 3 | 서버 권위, 30Hz 틱 루프, 치팅 방어 | `GameServer/GameLogic.cs`의 `Move`, `Step` / `GameHost.TickLoopAsync` |
| 4 | MySQL 설계, C# 연동, 트랜잭션, 저장 큐 | `sql/schema.sql`, `GameServer/Database.cs`의 `SaveMySqlAsync`, `MatchEnded` |
| 5 | Redis Sorted Set 랭킹, 캐시 | `Database.CacheAsync`, `RebuildRankCacheAsync`, `RankingAsync` |
| 6 | MongoDB 판 로그 | `Database.SaveLogAsync`, `RecentLogsAsync` |

클라이언트 예측은 쓰지 않았습니다. 기획서대로 새 위치는 서버만 계산합니다.

## 통신
- TCP: `[본문 길이 4바이트, 리틀 엔디언][JSON]`, 메시지 번호는 `Shared/Wire.cs`의 `Msg`
- UDP: `MOVE|playerId|seq|dir`, `STATE|tick|id,x,y|id,x,y`

## 기획서와 다르거나 덧붙인 점
- UDP 주소 등록용으로 `MOVE|playerId|0|-`를 보냅니다. 서버는 TCP 접속과 같은 IP일 때만 등록합니다.
- `matches` 행은 판이 시작될 때 미리 넣습니다. 비정상 종료한 판을 ABANDON으로 정리하기 위해서입니다.
- 추가: 메시지 40/41(최근 판 기록), Redis 랭킹 캐시, MongoDB 판 로그, 닉네임 승인 시 스테이지 목록 전달
- 추가: 이동 입력 최소 간격 50ms, 사망 후 0.7초 입력 무시
