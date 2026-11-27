# Morphy

Morphy는 파일을 끌어서 형식을 바꾸는 Windows 앱입니다. [Filee](https://filee.sh/)의 Ctrl 드래그 동작에서 영감을 받았습니다.

## 사용법

1. `Morphy.exe`를 실행합니다.
2. 파일 탐색기나 바탕 화면에서 **Ctrl**을 누른 채 변환할 파일을 끕니다.
3. 끌고 있는 파일 오른쪽에 나타나는 빠른 변환 패널에서 원하는 형식 위에 파일을 놓습니다. 오른쪽 공간이 부족하면 왼쪽에 열립니다. 결과는 기본적으로 원본 파일 옆에 저장됩니다.

본창의 **파일 추가** 또는 **Ctrl+O**로도 파일을 선택할 수 있습니다. 여러 파일을 추가하면 공통 변환 형식이 표시됩니다. 변환 기록에서 결과 파일의 위치를 바로 열 수 있습니다. 같은 이름의 결과 파일은 번호를 붙여 별도로 저장합니다.

창을 닫으면 알림 영역에서 계속 실행됩니다. 알림 영역 메뉴에서 앱을 다시 열거나 종료할 수 있습니다. **설정**에서 Ctrl 드래그와 Windows 로그인 시 실행을 제어할 수 있습니다.

## 변환 형식

| 파일 | 출력 형식 |
| --- | --- |
| 이미지 | PNG, JPG, WebP, AVIF, GIF, BMP, TIFF, ICO, PDF. HEIC, PSD 등 입력 지원 |
| PDF | PNG, JPG, WebP. 페이지마다 이미지 파일 생성 |
| 영상 | MP4, WebM, MKV, MOV, GIF 및 오디오 추출 |
| 오디오 | MP3, WAV, M4A, FLAC, OGG, Opus |
| 표 데이터 | CSV, TSV, JSON |
| Word 계열 | PDF, DOCX, ODT, RTF, TXT |
| Excel 계열 | PDF, XLSX, ODS, CSV |
| PowerPoint 계열 | PDF, PPTX, ODP |

영상과 오디오는 **FFmpeg**, Office 문서는 **LibreOffice**가 필요합니다. Morphy가 설치된 엔진을 찾아 사용하며, **설정**에서도 설치할 수 있습니다. 파일 변환은 로컬에서 실행됩니다. 변환 기록과 설정은 현재 Windows 계정의 `%LOCALAPPDATA%\Kixha\Morphy`에 저장됩니다.

## 빌드

Windows x64와 .NET 10 SDK가 필요합니다. 저장소 루트에서 다음 명령을 실행하면 자체 포함형 Windows 실행 파일이 만들어집니다.

```powershell
dotnet publish .\src\Morphy\Morphy.csproj -c Release -o .\publish
```

이미지 엔진과 .NET 런타임 관련 [고지문](src/Morphy/THIRD-PARTY-NOTICES.txt)은 앱의 설정에서도 열 수 있습니다.
