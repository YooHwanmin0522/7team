-- 2인 협동 미로 탈출 MySQL 스키마 (DB 이름: maze). 테이블 6개 + 뷰 1개
-- 게임 서버가 시작할 때 이 파일을 그대로 실행합니다. 여러 번 실행해도 안전합니다.
CREATE DATABASE IF NOT EXISTS maze CHARACTER SET utf8mb4;
USE maze;

CREATE TABLE IF NOT EXISTS players (
    id        INT AUTO_INCREMENT PRIMARY KEY,
    nickname  VARCHAR(12) NOT NULL,
    ip        VARCHAR(45) NOT NULL,
    joined_at DATETIME(3) NOT NULL,
    left_at   DATETIME(3) NULL
);

CREATE TABLE IF NOT EXISTS stages (
    id           INT PRIMARY KEY,
    name         VARCHAR(30) NOT NULL,
    width        INT NOT NULL,
    height       INT NOT NULL,
    map_data     JSON NOT NULL,
    spawn_points JSON NOT NULL,
    total_coins  INT NOT NULL
);

CREATE TABLE IF NOT EXISTS matches (
    id            BIGINT PRIMARY KEY,
    stage_id      INT NOT NULL,
    room_code     CHAR(6) NOT NULL,
    status        ENUM('CLEAR', 'ABANDON') NULL,
    attempt_count INT NOT NULL DEFAULT 1,
    started_at    DATETIME(3) NOT NULL,
    ended_at      DATETIME(3) NULL,
    clear_time_ms INT NULL,
    team_score    INT NOT NULL DEFAULT 0,
    FOREIGN KEY (stage_id) REFERENCES stages(id)
);

CREATE TABLE IF NOT EXISTS match_results (
    match_id        BIGINT NOT NULL,
    player_id       INT NOT NULL,
    coins_collected INT NOT NULL,
    deaths_count    INT NOT NULL,
    score           INT NOT NULL,
    PRIMARY KEY (match_id, player_id),
    FOREIGN KEY (match_id) REFERENCES matches(id),
    FOREIGN KEY (player_id) REFERENCES players(id)
);

CREATE TABLE IF NOT EXISTS item_types (
    id    INT AUTO_INCREMENT PRIMARY KEY,
    code  VARCHAR(20) NOT NULL UNIQUE,
    name  VARCHAR(30) NOT NULL,
    score INT NOT NULL
);

CREATE TABLE IF NOT EXISTS item_pickups (
    id           BIGINT AUTO_INCREMENT PRIMARY KEY,
    match_id     BIGINT NOT NULL,
    player_id    INT NOT NULL,
    item_type_id INT NOT NULL,
    attempt_no   INT NOT NULL,
    pos_x        INT NOT NULL,
    pos_y        INT NOT NULL,
    picked_at    DATETIME(3) NOT NULL,
    FOREIGN KEY (match_id, player_id) REFERENCES match_results(match_id, player_id),
    FOREIGN KEY (item_type_id) REFERENCES item_types(id)
);

CREATE OR REPLACE VIEW v_rankings AS
SELECT m.stage_id, m.id AS match_id,
       MIN(p.nickname) AS nickname1, MAX(p.nickname) AS nickname2,
       m.team_score, m.clear_time_ms, m.attempt_count
FROM matches m
JOIN match_results r ON r.match_id = m.id
JOIN players p ON p.id = r.player_id
WHERE m.status = 'CLEAR'
GROUP BY m.id;

INSERT IGNORE INTO item_types (code, name, score) VALUES ('COIN', '코인', 10);

INSERT IGNORE INTO stages (id, name, width, height, map_data, spawn_points, total_coins) VALUES
(1, '1. 첫걸음', 17, 13,
 '["#################", "#S.....C.......S#", "#.##.###.###.##.#", "#.C..#.....#..C.#", "#.##.#.###.#.##.#", "#....X.....X....#", "#.##...#G#...##.#", "#....X.....X....#", "#.##.#.###.#.##.#", "#.C..#.....#..C.#", "#.##.###.###.##.#", "#S.....C.......S#", "#################"]',
 '[[1, 1], [15, 1], [1, 11], [15, 11]]', 6);

INSERT IGNORE INTO stages (id, name, width, height, map_data, spawn_points, total_coins) VALUES
(2, '2. 가시 통로', 17, 13,
 '["#################", "#S...C..#......S#", "#.##X##.#.##X##.#", "#.#C....#....C#.#", "#.#.###...###.#.#", "#...X.......X...#", "###.#.##G##.#.###", "#...X.......X...#", "#.#.###...###.#.#", "#.#C....#....C#.#", "#.##X##.#.##X##.#", "#S.....C#C.....S#", "#################"]',
 '[[1, 1], [15, 1], [1, 11], [15, 11]]', 7);

INSERT IGNORE INTO stages (id, name, width, height, map_data, spawn_points, total_coins) VALUES
(3, '3. 함정 정원', 17, 13,
 '["#################", "#S..C..X....C..S#", "#.##.#...#.#.##.#", "#....#.X.#.#....#", "#X##...#...#.##X#", "#C...#.#X#.....C#", "#.##.#..G..#.##.#", "#C.....#X#.#...C#", "#X##.#...#...##X#", "#....#.#.X.#....#", "#.##.#.#...#.##.#", "#S..C....X..C..S#", "#################"]',
 '[[1, 1], [15, 1], [1, 11], [15, 11]]', 8);

