# Morphy

Morphy는 한컴오피스 없이 HWP·HWPX를 PDF나 페이지별 이미지로 변환하고, 문서 속 표와 선택한 텍스트를 꺼내 다시 쓸 수 있는 Windows 앱입니다. 파일과 텍스트는 PC에서 처리합니다.

Morphy is a local Windows file converter with HWP/HWPX rendering, table extraction, and an encrypted text shelf.

## 사용법

**[GitHub Releases에서 Windows x64 설치 파일 받기](https://github.com/kimhapool/Morphy/releases/latest)**. MSI를 실행한 뒤 시작 메뉴에서 Morphy를 엽니다.

1. `Morphy.exe`를 실행합니다.
2. 파일 탐색기나 바탕 화면에서 **Ctrl**을 누른 채 변환할 파일을 끕니다.
3. 끌고 있는 파일 오른쪽에 나타나는 빠른 변환 패널에서 원하는 형식 위에 파일을 놓습니다. 오른쪽 공간이 부족하면 왼쪽에 열립니다. 결과는 기본적으로 원본 파일 옆에 저장됩니다.

선택 가능한 형식이 3개 이상이면 형식 수만큼 변이 있는 다각형으로 표시됩니다. 예를 들어 형식이 6개면 육각형으로 열립니다.

MSI로 설치하면 파일 한 개를 우클릭한 후 **Morphy로 변환**을 선택할 수 있습니다. Windows 11에서는 **더 많은 옵션 표시**에 있습니다. 메뉴에서 클릭하거나 방향키로 형식을 선택한 뒤 Enter를 누르세요. Esc로 닫을 수 있습니다.

본창의 **파일 추가** 또는 **Ctrl+O**로도 파일을 선택할 수 있습니다. 여러 파일을 추가하면 공통 변환 형식이 표시됩니다. 변환 기록에서 결과 파일의 위치를 바로 열 수 있습니다. 같은 이름의 결과 파일은 번호를 붙여 별도로 저장합니다.

본창의 원형 게이지는 각 파일의 진행률을 같은 비중으로 합산합니다. 한글 페이지 출력과 PDF 이미지 변환은 처리한 페이지 수를, 동영상과 오디오는 인코딩한 시간을 반영합니다. 세부 진행률을 제공하지 않는 엔진에서는 준비, 변환, 검증, 저장 단계에 맞춰 수치가 바뀝니다. 빠른 변환 진행창의 × 버튼은 표시 중인 파일만 취소합니다.

변환 중간 파일은 Windows 임시 폴더에서 처리합니다. 다른 드라이브로 저장하면 복사가 끝날 때까지 저장 위치에 임시 파일이 표시될 수 있습니다.

창을 닫으면 알림 영역에서 계속 실행됩니다. 알림 영역 메뉴에서 앱을 다시 열거나 종료할 수 있습니다. **설정**에서 파일 드래그 키를 Ctrl 또는 Ctrl+Alt로 지정하고 Windows 로그인 시 실행을 제어할 수 있습니다. 드래그 중 보조 키를 놓거나 Esc를 누르면 변환 메뉴가 사라집니다.

### 텍스트 보관함

1. 텍스트를 선택하고, `Ctrl`을 누른 채 화면 상단 중앙으로 끌어 보관 영역에 놓습니다.
2. `Ctrl+W`로 같은 크기의 보관함을 열고, 표시된 텍스트를 원하는 입력란으로 끌어 놓습니다. 항목이 여러 개면 좌우 화살표 또는 마우스 휠로 넘깁니다.
3. 보관함 바깥을 클릭하면 화면 위쪽으로 접힙니다.

보관함을 열고 `Ctrl+F`를 누르면 저장한 텍스트를 검색할 수 있습니다. 항목을 우클릭하면 복사, TXT 저장, 삭제가 가능합니다. **설정 → 보관함 단축키**에서 Ctrl 또는 Alt가 포함된 문자·숫자·F1–F11 조합을 지정하거나 단축키를 끌 수 있습니다. 알림 영역에서도 보관함을 열 수 있습니다.

보관한 텍스트는 현재 Windows 계정용 DPAPI로 암호화하여 `%LOCALAPPDATA%\Kixha\Morphy\text-shelf.json`에 저장됩니다. 이전 버전의 평문 보관함은 읽은 뒤 암호화합니다. 암호화는 다른 Windows 계정에서 저장 파일이 직접 읽히지 않도록 보호합니다. 사용자가 TXT로 내보낸 파일에는 암호화를 적용하지 않습니다. **설정 → 보관함 → 전체 삭제**에서 보관함을 비울 수 있습니다.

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
| Excel 계열 | PDF, XLSX, ODS, CSV, HWP, HWPX, 페이지별 이미지. XLS·XLSX는 TSV 출력 지원 |
| PowerPoint 계열 | PDF, PPTX, ODP, HWP, HWPX, 페이지별 이미지 |

한글 변환 엔진 [rhwp 0.9.1](https://github.com/edwardkim/rhwp/releases/tag/v0.9.1)은 실행 파일에 포함됩니다. HWP·HWPX 간 변환과 PDF·이미지 저장은 한컴오피스 없이 로컬에서 동작합니다. 영상·오디오에는 **FFmpeg**가 필요합니다.

`XLS/XLSX → CSV·TSV`, `DOCX → TXT`, `CSV·TSV·JSON → XLSX`는 별도 엔진 설치 없이 동작합니다. 엑셀은 기본적으로 첫 시트를 사용하며, **설정 → 엑셀 시트 내보내기 → 모든 시트**를 고르면 시트를 원래 순서대로 개별 파일로 저장합니다. 결과에는 표시 서식과 저장된 수식 결과를 사용합니다. 수식 계산이나 재계산은 실행하지 않으며, 저장된 값이 없으면 해당 셀이 비어 있을 수 있습니다.

내장 표 내보내기는 원본 64 MiB까지 처리합니다. 모든 시트 출력은 최대 500개 시트와 총 1,000만 셀을 지원합니다. 첫 시트 CSV 및 DOCX TXT는 내장 경로의 제한에 걸렸을 때 이미 준비된 LibreOffice를 사용할 수 있습니다.

### Word·Excel·PowerPoint PDF

DOCX·XLSX·PPTX는 설치된 데스크톱 Word·Excel·PowerPoint의 PDF 내보내기를 우선 사용합니다. Morphy는 별도 변환 프로세스에서 임시 복사본을 읽기 전용으로 열고 매크로 실행을 제한합니다. 같은 Office 앱이 열려 있으면 Morphy가 해당 세션에 연결하지 않고 다른 사용 가능한 경로를 시도합니다. **설정 → Office PDF 처리**에서 Morphy 내장 엔진을 우선할 수도 있습니다.

Morphy 내장 엔진은 파일의 구조를 읽고 텍스트, 표, 지원하는 이미지를 PDF 페이지에 직접 배치합니다. 한국어 텍스트는 검색·선택할 수 있습니다. 내장 경로로 변환하면 글꼴과 페이지 나눔이 원본과 달라질 수 있으며 결과에 이 경로를 표시합니다.

| 입력 | 내장 PDF 범위 |
| --- | --- |
| DOCX | 본문, 제목, 기본 글자 서식, 단순 표. 머리말, 각주, 그림, 번호 목록, 병합 표는 Office 또는 LibreOffice 필요 |
| XLSX | 보이는 시트의 값·표시 형식·저장된 수식 결과. 숨김, 그래프, 병합 셀, 사용자 지정 인쇄 영역은 Office 또는 LibreOffice 필요 |
| PPTX | 위치가 명시된 기본 텍스트 상자와 PNG·JPEG 그림. 마스터 그래픽, 그래프, 회전 도형은 Office 또는 LibreOffice 필요 |

페이지별 이미지 출력에도 같은 PDF 변환 경로를 사용합니다. 구형 DOC·XLS·PPT, ODF, DOCX·ODT·RTF 편집본 생성 등에는 기존 LibreOffice 경로를 사용합니다.

이미 설치된 LibreOffice를 우선 사용합니다. 없으면 **설정 → Office 엔진 → 엔진 받기**로 공식 LibreOffice 26.8.3 Windows x64 패키지(약 376 MB)를 내려받습니다. SHA-256을 검증한 뒤 실행에 필요한 배포 파일을 `%LOCALAPPDATA%\Kixha\Morphy\engines\office-26.8.3`에 풉니다. 오피스 앱을 Windows에 등록하거나 기본 파일 연결을 바꾸지 않습니다. 압축을 푼 런타임에는 약 1.5 GiB의 공간이 필요합니다.

문서에서 추출한 표는 XLSX에서 표별 시트로, CSV·TSV에서는 표별 파일로 저장됩니다. PDF는 엔진이 인식한 표와 텍스트로 편집본을 만들며 스캔 PDF에는 OCR을 적용하지 않습니다. 원본 문서의 조판을 유지하는 용도로 PDF 또는 페이지별 이미지 출력을 사용할 수 있습니다. 변환 기록과 설정은 현재 Windows 계정의 `%LOCALAPPDATA%\Kixha\Morphy`에 저장됩니다.

엑셀과 표 데이터를 HWP·HWPX로 변환할 때 편집 가능한 표 재구성이 실패하면 페이지 모양을 유지하는 변환을 시도합니다. 이 경우 표의 셀을 개별 편집하기 어려울 수 있습니다.

## 설치 파일 검증

[릴리즈](https://github.com/kimhapool/Morphy/releases)에서 MSI와 SHA-256을 확인할 수 있습니다. MSI에는 Authenticode 서명이 없습니다. PowerShell에서 다운로드한 파일의 SHA-256을 계산해 릴리즈의 값과 비교하세요.

```powershell
Get-FileHash .\Morphy-0.3.0.1-x64.msi -Algorithm SHA256
```

[변경 사항](CHANGELOG.md)과 [보안 제보 안내](SECURITY.md)를 확인하세요. 빠른 변환의 Ctrl 드래그 동작은 [Filee](https://filee.sh/)에서 영감을 받았습니다.

## 빌드

Windows x64와 .NET 10 SDK가 필요합니다. 저장소 루트에서 다음 명령을 실행하면 자체 포함형 Windows 실행 파일이 만들어집니다.

```powershell
dotnet publish .\src\Morphy\Morphy.csproj -c Release -o .\publish
```

MSI를 만드는 경우 WiX 5.0.2를 설치하고 아래 명령을 실행합니다.

```powershell
dotnet tool install --global wix --version 5.0.2
Push-Location .\installer
wix build .\Morphy.wxs -arch x64 -d Version=0.3.1 -d "PublishDir=$((Resolve-Path ..\publish).Path)" -o ..\publish\Morphy-0.3.0.1-x64.msi
Pop-Location
```

앱 버전은 `0.3.0.1`입니다. Windows Installer는 버전의 앞 세 자리만 비교하므로 `0.3.0`에서 업그레이드할 수 있도록 MSI 내부 버전은 `0.3.1`을 사용합니다.

첫 빌드에서 rhwp Windows 배포 ZIP을 내려받고 SHA-256을 검증합니다. 압축에 포함된 rhwp 라이선스와 고지문은 첫 한글 변환 시 `%LOCALAPPDATA%\Kixha\Morphy\engines\rhwp-0.9.1`에 엔진과 함께 풀립니다. 이미지 엔진과 .NET 런타임 관련 [고지문](src/Morphy/THIRD-PARTY-NOTICES.txt)은 앱의 설정에서도 열 수 있습니다.

Windows에서 `dotnet run --project .\tests\Morphy.Smoke -c Release`로 내장 변환, 한글 페이지 렌더링, 출력 이름 충돌, 실패 처리 회귀 테스트를 실행할 수 있습니다.

## 버전 규칙

변경 작업을 마치면 프로젝트 소유자에게 릴리즈 공개 여부를 확인합니다.

1. 첫째 자리. 정식 출시 전에는 `0`을 유지합니다. 정식 출시부터 `1`로 시작하고 이후 대규모 패치마다 올립니다.
2. 둘째 자리. 새 기능을 추가하면 올립니다.
3. 셋째 자리. 기존 기능을 수정하면 올립니다.
4. 넷째 자리. 버그 수정만 포함한 버전에 붙입니다. 같은 기준 버전의 첫 버그 수정판에서 `1`로 시작해 후속 버그 수정판마다 올립니다.
