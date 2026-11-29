# Morphy

Morphy는 HWP·PDF·이미지를 로컬에서 변환하고, 문서의 표를 Excel과 CSV로 꺼낼 수 있는 Windows 앱입니다. 빠른 변환의 Ctrl 드래그 동작은 [Filee](https://filee.sh/)에서 영감을 받았습니다.

Morphy is a Windows drag-and-drop file converter with local HWP/HWPX conversion, page image export and table extraction.

## 사용법

**[GitHub Releases에서 Windows x64 설치 파일 받기](https://github.com/kimhapool/Morphy/releases/latest)**. MSI를 실행한 뒤 시작 메뉴에서 Morphy를 엽니다.

1. `Morphy.exe`를 실행합니다.
2. 파일 탐색기나 바탕 화면에서 **Ctrl**을 누른 채 변환할 파일을 끕니다.
3. 끌고 있는 파일 오른쪽에 나타나는 빠른 변환 패널에서 원하는 형식 위에 파일을 놓습니다. 오른쪽 공간이 부족하면 왼쪽에 열립니다. 결과는 기본적으로 원본 파일 옆에 저장됩니다.

선택 가능한 형식이 3개 이상이면 형식 수만큼 변이 있는 다각형으로 표시됩니다. 예를 들어 형식이 6개면 육각형으로 열립니다.

MSI로 설치하면 파일 한 개를 우클릭한 후 **Morphy로 변환**을 선택할 수 있습니다. 열리는 빠른 변환 메뉴에서 원하는 형식을 클릭합니다. Windows 11에서는 **더 많은 옵션 표시**에 있습니다.

본창의 **파일 추가** 또는 **Ctrl+O**로도 파일을 선택할 수 있습니다. 여러 파일을 추가하면 공통 변환 형식이 표시됩니다. 변환 기록에서 결과 파일의 위치를 바로 열 수 있습니다. 같은 이름의 결과 파일은 번호를 붙여 별도로 저장합니다.

창을 닫으면 알림 영역에서 계속 실행됩니다. 알림 영역 메뉴에서 앱을 다시 열거나 종료할 수 있습니다. **설정**에서 Ctrl 드래그와 Windows 로그인 시 실행을 제어할 수 있습니다.

### 텍스트 보관함

1. 텍스트를 선택하고, `Ctrl`을 누른 채 화면 상단 중앙으로 끌어 보관 영역에 놓습니다.
2. `Ctrl+W`로 같은 크기의 보관함을 열고, 표시된 텍스트를 원하는 입력란으로 끌어 놓습니다. 항목이 여러 개면 좌우 화살표 또는 마우스 휠로 넘깁니다.

보관한 텍스트는 현재 Windows 계정용 DPAPI로 암호화하여 `%LOCALAPPDATA%\Kixha\Morphy\text-shelf.json`에 저장됩니다. 이전 버전의 평문 보관함은 읽은 뒤 암호화 형식으로 옮깁니다. 항목은 우클릭하여 개별 삭제하거나 **설정 → 보관함 → 전체 삭제**에서 지울 수 있습니다. 설정에서 전역 단축키를 `Ctrl+W`, `Ctrl+Alt+W` 또는 사용 안 함으로 선택할 수 있습니다. 알림 영역에서도 보관함을 열 수 있습니다.

## 변환 형식

| 파일 | 출력 형식 |
| --- | --- |
| 이미지 | PNG, JPG, WebP, AVIF, GIF, BMP, TIFF, ICO, PDF, HWP, HWPX. HEIC, PSD 등 입력 지원 |
| PDF | 페이지별 이미지, HWP, HWPX, DOCX, ODT, RTF, TXT, HTML, Markdown 및 표 추출(XLSX, CSV, TSV) |
| 한글 HWP·HWPX | 서로 변환, PDF, 페이지별 PNG·JPG·WebP·TIFF·BMP·AVIF·GIF·SVG, DOCX·ODT·RTF·TXT·HTML·Markdown, 표 추출(XLSX, CSV, TSV) |
| 영상 | MP4, WebM, MKV, MOV, GIF 및 오디오 추출 |
| 오디오 | MP3, WAV, M4A, FLAC, OGG, Opus |
| 표 데이터 | CSV, TSV, JSON, XLSX, PDF, HWP, HWPX, 페이지별 이미지 |
| Word 계열 | PDF, DOCX, ODT, RTF, TXT, HWP, HWPX, 페이지별 이미지 |
| Excel 계열 | PDF, XLSX, ODS, CSV, HWP, HWPX, 페이지별 이미지 |
| PowerPoint 계열 | PDF, PPTX, ODP, HWP, HWPX, 페이지별 이미지 |

한글 변환 엔진 [rhwp 0.9.1](https://github.com/edwardkim/rhwp/releases/tag/v0.9.1)은 실행 파일에 포함됩니다. HWP·HWPX 간 변환과 PDF·이미지 저장은 한컴오피스 없이 로컬에서 동작합니다. 영상·오디오에는 **FFmpeg**, Office 파일을 열거나 DOCX·ODT·RTF로 저장할 때는 **LibreOffice 변환 엔진**이 필요합니다.

`XLS/XLSX → CSV`와 `DOCX → TXT`는 Morphy 내장 기능으로 동작합니다. CSV에는 첫 시트의 값과 문서에 저장된 수식 결과가 들어갑니다. TXT에는 본문과 표의 텍스트가 들어갑니다. 내장 경로의 원본 크기 한도는 64 MiB이며, 한도를 넘는 파일은 이미 준비된 Office 엔진이 있으면 기존 경로로 처리합니다. Office 문서를 PDF나 이미지로 렌더링하려면 Office 엔진이 필요합니다.

이미 설치된 LibreOffice를 우선 사용합니다. 없으면 **설정 → Office 엔진 → 엔진 받기**로 공식 LibreOffice 26.8.3 Windows x64 패키지(약 376 MB)를 내려받습니다. SHA-256을 검증한 뒤 실행에 필요한 배포 파일을 `%LOCALAPPDATA%\Kixha\Morphy\engines\office-26.8.3`에 풉니다. 오피스 앱을 Windows에 등록하거나 기본 파일 연결을 바꾸지 않습니다. 압축을 푼 런타임에는 약 1.5 GiB의 공간이 필요합니다.

문서에서 추출한 표는 XLSX에서 표별 시트로, CSV·TSV에서는 표별 파일로 저장됩니다. PDF는 엔진이 인식한 표와 텍스트로 편집본을 만들며 스캔 PDF에는 OCR을 적용하지 않습니다. 원본 문서의 조판을 유지하는 용도로 PDF 또는 페이지별 이미지 출력을 사용할 수 있습니다. 변환 기록과 설정은 현재 Windows 계정의 `%LOCALAPPDATA%\Kixha\Morphy`에 저장됩니다.

## 빌드

Windows x64와 .NET 10 SDK가 필요합니다. 저장소 루트에서 다음 명령을 실행하면 자체 포함형 Windows 실행 파일이 만들어집니다.

```powershell
dotnet publish .\src\Morphy\Morphy.csproj -c Release -o .\publish
```

MSI를 만드는 경우 WiX 5.0.2를 설치하고 아래 명령을 실행합니다.

```powershell
dotnet tool install --global wix --version 5.0.2
Push-Location .\installer
wix build .\Morphy.wxs -arch x64 -d Version=0.1.5 -d "PublishDir=$((Resolve-Path ..\publish).Path)" -o ..\publish\Morphy-0.1.3.2-x64.msi
Pop-Location
```

앱과 GitHub 릴리즈 버전은 `0.1.3.2`입니다. Windows Installer는 업그레이드 비교에 버전의 처음 세 필드만 사용하므로 이 패키지의 내부 버전은 `0.1.5`입니다.

첫 빌드에서 rhwp Windows 배포 ZIP을 내려받고 SHA-256을 검증합니다. 압축에 포함된 rhwp 라이선스와 고지문은 첫 한글 변환 시 `%LOCALAPPDATA%\Kixha\Morphy\engines\rhwp-0.9.1`에 엔진과 함께 풀립니다. 이미지 엔진과 .NET 런타임 관련 [고지문](src/Morphy/THIRD-PARTY-NOTICES.txt)은 앱의 설정에서도 열 수 있습니다.
