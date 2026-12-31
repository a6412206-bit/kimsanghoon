https://github.com/Bassman2/MediaDevices (MIT, 커밋 3f6368b)의 소스에 수정을 더한 것이다. 바꾼 곳에는 `[수정]` 주석이 있다.

- 이름이나 제조사 정보가 없는 기기 하나 때문에 전체 기기 검색이 실패하던 문제
- 긴 기기 이름을 읽을 때 메모리를 모자라게 잡던 문제
- 확인하고 지우기(`DeleteIfSame`)와 오류를 숨기지 않는 목록 읽기(`GetChildIdsStrict`) 추가
