# Third-party notices

SuperSearch is licensed under the MIT License (see LICENSE). The release download also contains
the following third-party software, each under its own license. None of it is modified.

| Component | Used for | License | Source |
|---|---|---|---|
| .NET runtime and Windows Desktop (WPF) runtime | Running the program without an install | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf |
| C#/WinRT projection of the Windows SDK (Microsoft.Windows.SDK.NET, WinRT.Runtime) | Calling the OCR, imaging and PDF features built into Windows | MIT | https://github.com/microsoft/CsWinRT |
| PdfPig (UglyToad.PdfPig and its sub-packages) | Reading text from PDF files | Apache License 2.0 | https://github.com/UglyToad/PdfPig |
| MsgReader | Reading Outlook .msg and .eml emails and their attachments | MIT | https://github.com/Sicos1977/MSGReader |
| OpenMcdf | Reading the compound-file format of .msg files (used by MsgReader) | Mozilla Public License 2.0 | https://github.com/ironfede/openmcdf |
| RtfPipe | Converting rich-text email bodies (used by MsgReader) | MIT | https://github.com/erdomke/RtfPipe |
| UTF.Unknown | Detecting text encodings (used by MsgReader) | Mozilla Public License 1.1 | https://github.com/CharsetDetector/UTF-unknown |
| Microsoft.IO.RecyclableMemoryStream | Memory streams (used by MsgReader) | MIT | https://github.com/microsoft/Microsoft.IO.RecyclableMemoryStream |
| Microsoft.Maui.Graphics | Graphics types (used by MsgReader; its native Win2D part is not included) | MIT | https://github.com/dotnet/maui |
| System.Security.Cryptography.Pkcs | Signed/encrypted email support (used by MsgReader) | MIT | https://github.com/dotnet/runtime |

Text recognition (OCR), picture decoding and PDF page rendering use components that are part of Windows
itself (Windows.Media.Ocr, Windows Imaging Component, Windows.Data.Pdf); they are not included in the download.

The full license texts are available at the source links above. The Apache License 2.0 text is at
https://www.apache.org/licenses/LICENSE-2.0, the Mozilla Public License 2.0 at https://mozilla.org/MPL/2.0/,
and the Mozilla Public License 1.1 at https://www.mozilla.org/MPL/1.1/. The source code of the MPL-licensed
components is available at the links above.
