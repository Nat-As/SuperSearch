# Third-party notices

SuperSearch is licensed under the MIT License (see LICENSE). The release download also contains
the following third-party software, each under its own license. None of it is modified.

| Component | Used for | License | Source |
|---|---|---|---|
| .NET runtime and Windows Desktop (WPF) runtime | Running the program without an install | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf |
| C#/WinRT projection of the Windows SDK (Microsoft.Windows.SDK.NET, WinRT.Runtime) | Calling the OCR, imaging and PDF features built into Windows | MIT | https://github.com/microsoft/CsWinRT |
| PdfPig (UglyToad.PdfPig and its sub-packages) | Reading text from PDF files | Apache License 2.0 | https://github.com/UglyToad/PdfPig |
| OpenMcdf | Reading the compound-file container of Outlook .msg files | Mozilla Public License 2.0 | https://github.com/ironfede/openmcdf |

Text recognition (OCR), picture decoding and PDF page rendering use components that are part of Windows
itself (Windows.Media.Ocr, Windows Imaging Component, Windows.Data.Pdf); they are not included in the download.
Tesseract OCR, if you install it yourself, is a separate program that SuperSearch starts; it is not included.

The full license texts are available at the source links above. The Apache License 2.0 text is at
https://www.apache.org/licenses/LICENSE-2.0 and the Mozilla Public License 2.0 at https://mozilla.org/MPL/2.0/.
The source code of OpenMcdf (MPL-2.0) is available at the link above.
