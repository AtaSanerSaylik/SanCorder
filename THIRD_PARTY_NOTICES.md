# Third-party notices

SanCorder itself is MIT licensed (see `LICENSE`). The installer also ships the
components below, each under its own license.

## FFmpeg

SanCorder runs `ffmpeg.exe` as a separate program for capture, encoding and
export. It is not linked into SanCorder.

- Build: FFmpeg 9.1 "essentials" static build for Windows by gyan.dev
- License: GNU General Public License v3 (full text in `licenses/FFmpeg-LICENSE.txt`)
- Source code: https://github.com/FFmpeg/FFmpeg (the exact commit is listed in
  `licenses/FFmpeg-README.txt`); build scripts and archives: https://www.gyan.dev/ffmpeg/builds/
- FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.

## .NET

The installer contains the .NET 10 runtime and Windows Forms, by Microsoft and
the .NET Foundation, under the MIT license.
https://github.com/dotnet/runtime/blob/main/LICENSE.TXT and
https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT

## Microsoft Edge WebView2 SDK

`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll` and
`WebView2Loader.dll` come from the WebView2 SDK. The WebView2 Runtime itself is
part of Windows and is not shipped with SanCorder.

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Fonts

The interface uses Bahnschrift and Segoe UI, which come with Windows. No font
files are included.
