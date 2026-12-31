# 1단계: 가져오기 구현 계획

**Goal:** 아이폰을 꽂으면 사진·영상을 보고, 골라서 PC에 원본 그대로 저장하는 윈도우 프로그램.
**Architecture:** `Core`(net10.0)는 화면과 아이폰을 모르는 순수 로직이라 어디서나 시험한다. `App`(WPF)은 화면과 WPD 연결만 맡는다. `SimulatedPhone`을 자동 시험과 `--demo` 실행에 함께 쓴다.
**Tech Stack:** .NET 10, WPF, MediaDevices 2.0.0(WPD), Magick.NET(HEIC→JPG), xUnit
**Spec:** docs/superpowers/specs/2026-12-30-iphone-manager-design.md
**실행 방식:** 이 세션에서 직접 순서대로 구현. 삭제(2단계)와 앱 삭제(3단계)는 실기기 확인 뒤 별도 계획.

## Global Constraints
- 윈도우 10·11 64비트, 단일 exe, 인터넷 전송 없음
- 저장 경로 `저장 위치\yyyy\yyyy-MM\`, 날짜 없으면 `날짜 없음`
- 기존 파일을 덮어쓰지 않는다. 크기가 원본과 같을 때만 "저장됨"
- 1단계에서는 아이폰의 내용을 바꾸는 코드를 넣지 않는다(읽기 전용 연결)

## Review Focus (각 항목에 시험 있음)
1. 전송 중 케이블이 뽑힘 → 임시 파일이 남지 않고 나머지만 다시 받는다
2. PC에서 저장본을 지우거나 옮김 → "저장됨"이 풀린다
3. 이름은 같고 내용이 다른 파일 → 둘 다 보존된다
4. 기록 파일의 마지막 줄이 깨짐 → 나머지 기록은 살아 있다
5. 한 파일만 읽기 실패 → 나머지는 계속 받고 실패로 보고한다

## Tasks
1. **모델·묶기** `MediaFile`, `MediaItem`, `MediaGrouper.Group(files) -> List<MediaItem>`: 라이브 포토, `IMG_E`, `.AAE`, RAW+JPG 묶음. 다른 폴더의 같은 이름은 묶지 않는다.
2. **기록** `ImportLedger.Find(phoneId, file)`, `IsSaved(phoneId, item)`: 한 줄씩 추가하는 JSON. 매번 실제 파일 존재와 크기를 확인한다.
3. **가져오기** `Importer.Import(phone, items, options, progress, ct) -> ImportResult`: 공간 확인, 임시 파일, 크기 확인, 이름 충돌, 취소, 연결 끊김, JPG 사본, 영상 길이.
4. **아이폰 연결** `WpdPhoneFinder`, `WpdPhone`(App): 목록, 썸네일, 읽기. 잠김·신뢰 안 됨은 `PhoneNotReadyException`.
5. **화면** 필터, 기간, 정렬, 가상화된 목록, 진행률, 이어받기.
6. **배포** 단일 exe, 사용 안내, 확인표.
