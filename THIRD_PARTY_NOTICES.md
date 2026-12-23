# Third-party notices

Hyperglide for Windows is under the MIT license (see [LICENSE](LICENSE)). This file lists the third-party code and models it uses. Each license was checked on 2026-12-22 in the package itself, its repository or the model card.

## Original projects

| Name | Source | License |
| --- | --- | --- |
| Hyperglide for macOS, which this program is a port of | https://github.com/Szewowsky/Hyperglide | MIT ([text](#mit-license)), Copyright (c) 2026 Hyperglide contributors |
| Glide, which Hyperglide is based on | https://github.com/kendrekaran/glide | MIT ([text](#mit-license)), Copyright (c) 2026 Glide contributors |

## Packages in the program

| Name | Version | Source | License |
| --- | --- | --- | --- |
| Interop.UIAutomationClient | 10.19041.0 | https://github.com/Roemer/UIAutomation-Interop | MIT ([text](#mit-license)), Copyright (c) 2019 Roman |
| NAudio.Wasapi, NAudio.Core | 3.4.0 | https://github.com/naudio/NAudio | MIT ([text](#mit-license)), © Mark Heath 2026 |
| SharpZipLib | 1.4.2 | https://github.com/icsharpcode/SharpZipLib | MIT ([text](#mit-license)), Copyright © 2000-2022 SharpZipLib Contributors |
| WebRTC audio processing module (`webrtc-apm.dll`), in the PulseAudio project's version, built for SoundFlow.Extensions.WebRtc.Apm | 1.4.2 | https://gitlab.freedesktop.org/pulseaudio/webrtc-audio-processing, https://github.com/LSXPrime/SoundFlow | BSD-3-Clause ([text](#bsd-3-clause-license-webrtc)), Copyright (c) 2011, The WebRTC project authors; the package: MIT ([text](#mit-license)), Copyright (c) 2025 LSXPrime |
| Vortice.Direct3D11, Vortice.D3DCompiler, Vortice.DirectComposition, with Vortice.DirectX, Vortice.DXGI and Vortice.Direct2D1 | 3.9.0 | https://github.com/amerkoleci/Vortice.Windows | MIT ([text](#mit-license)), Copyright (c) Amer Koleci and Contributors |
| Vortice.Mathematics | 2.1.0 | https://github.com/amerkoleci/Vortice.Mathematics | MIT ([text](#mit-license)), Copyright (c) Amer Koleci and Contributors |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta | https://github.com/SharpGenTools/SharpGenTools | MIT ([text](#mit-license)), (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci |
| QRCoder | 1.8.1 | https://github.com/Shane32/QRCoder | MIT ([text](#mit-license)), Copyright (c) 2013-2025 Raffael Herrmann, 2024-2025 Shane Krueger |
| System.Speech | 10.0.0 | https://github.com/dotnet/dotnet | MIT ([text](#mit-license)), © Microsoft Corporation, © .NET Foundation and Contributors |
| System.Numerics.Tensors | 9.0.0 | https://github.com/dotnet/runtime | MIT ([text](#mit-license)), © Microsoft Corporation, © .NET Foundation and Contributors |
| Microsoft.Extensions.AI.Abstractions | 11.1.0 | https://github.com/dotnet/extensions | MIT ([text](#mit-license)), © Microsoft Corporation |
| Whisper.net | 1.9.6 | https://github.com/sandrohanea/whisper.net | MIT ([text](#mit-license)), Copyright (c) 2024 sandrohanea |
| Whisper.net.Runtime, Whisper.net.Runtime.Vulkan: builds of whisper.cpp and ggml | 1.9.6 | https://github.com/ggml-org/whisper.cpp | MIT ([text](#mit-license)), Copyright (c) 2023-2026 The ggml authors |
| org.k2fsa.sherpa.onnx and its Windows runtime | 2.0.4 | https://github.com/k2-fsa/sherpa-onnx | Apache-2.0 ([text](#apache-license-20)), Copyright 2019-2023 Xiaomi Corporation |
| ONNX Runtime (`onnxruntime.dll`, comes with sherpa-onnx) | | https://github.com/microsoft/onnxruntime | MIT ([text](#mit-license)), Copyright (c) Microsoft Corporation; [its own third-party notices](https://github.com/microsoft/onnxruntime/blob/main/ThirdPartyNotices.txt) |

The program includes the .NET runtime and Windows Presentation Foundation (https://github.com/dotnet/runtime, https://github.com/dotnet/wpf): MIT ([text](#mit-license)), © .NET Foundation and Contributors; [the runtime's own third-party notices](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT).

The installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php), Copyright © 1997-2026 Jordan Russell, portions Copyright © 2000-2026 Martijn Laan.

Microsoft.Windows.CsWin32 0.3.298 (MIT ([text](#mit-license)), © Microsoft Corporation) generates source code during the build. The package itself isn't part of the program.

### Compiled into sherpa-onnx

Libraries that the build files of sherpa-onnx 2.0.4 add to `sherpa-onnx-c-api.dll`:

| Name | Source | License |
| --- | --- | --- |
| kaldi-native-fbank | https://github.com/csukuangfj/kaldi-native-fbank | Apache-2.0 ([text](#apache-license-20)) |
| kaldi-native-io | https://github.com/csukuangfj/kaldi_native_io | Apache-2.0 ([text](#apache-license-20)) |
| kaldi-hmm-gmm | https://github.com/csukuangfj/kaldi-hmm-gmm | Apache-2.0 ([text](#apache-license-20)) |
| kaldi-decoder | https://github.com/k2-fsa/kaldi-decoder | Apache-2.0 ([text](#apache-license-20)) |
| kaldifst | https://github.com/k2-fsa/kaldifst | Apache-2.0 ([text](#apache-license-20)) |
| OpenFst | https://github.com/csukuangfj/openfst | Apache-2.0 ([text](#apache-license-20)) |
| simple-sentencepiece | https://github.com/pkufool/simple-sentencepiece | Apache-2.0 ([text](#apache-license-20)) |
| KISS FFT | https://github.com/mborgerding/kissfft | BSD 3-Clause ([text](#kiss-fft)) |
| hclust-cpp, with fastcluster | https://github.com/csukuangfj/hclust-cpp | BSD 2-Clause ([text](#hclust-cpp-and-fastcluster)) |
| utf8proc | https://github.com/JuliaStrings/utf8proc | MIT ([text](#mit-license)), Copyright © 2014-2021 by Steven G. Johnson, Jiahao Chen, Tony Kelman, Jonas Fonseca, and other contributors; Copyright (c) 2009, 2013 Public Software Group e. V., Berlin, Germany; Unicode data under [its own terms](#unicode-data-in-utf8proc) |
| JSON for Modern C++ | https://github.com/nlohmann/json | MIT ([text](#mit-license)), Copyright (c) 2013-2026 Niels Lohmann |

## Speech models

The program contains no models. It downloads the one you choose.

| Model | Source | License |
| --- | --- | --- |
| Parakeet TDT 0.6B v3 by NVIDIA | https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3 | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/legalcode.en) |
| Its int8 ONNX conversion by the sherpa-onnx project, the file the program downloads | https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models | CC BY 4.0, as the original; separate terms for the conversion to be confirmed (licencja do potwierdzenia). Changed: converted to ONNX and quantized to 8 bits |
| Whisper large-v3-turbo by OpenAI | https://huggingface.co/openai/whisper-large-v3-turbo | MIT ([text](#mit-license)), Copyright (c) 2022 OpenAI |
| Its GGML conversion (q5_0) by the whisper.cpp project, the file the program downloads | https://huggingface.co/ggerganov/whisper.cpp | MIT ([text](#mit-license)), Copyright (c) 2023-2026 The ggml authors |
| Kokoro 82M v1.0 by hexgrad, the voice of Jarvis, with its British word list from misaki | https://huggingface.co/hexgrad/Kokoro-82M | Apache-2.0 ([text](#apache-license-20)) |
| Its ONNX conversion by the sherpa-onnx project, the file the program downloads | https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models | Apache-2.0 ([text](#apache-license-20)), as the original. Changed: converted to ONNX |
| CAM++ (`speech_campplus_sv_zh_en_16k-common_advanced`) by the 3D-Speaker project, which tells voices apart | https://modelscope.cn/models/iic/speech_campplus_sv_zh_en_16k-common_advanced | Apache-2.0 ([text](#apache-license-20)) |
| Its ONNX conversion by the sherpa-onnx project, the file the program downloads | https://github.com/k2-fsa/sherpa-onnx/releases/tag/speaker-recongition-models | Apache-2.0 ([text](#apache-license-20)), as the original. Changed: converted to ONNX |

## Programs Hyperglide talks to

Codex CLI, Claude Code, OpenCode, Ollama, LM Studio, OBS Studio and T3 Code are separate programs you install yourself. None of their code is included here.

## License texts

### MIT License

Applies to the MIT entries above, each with its own copyright line.

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### BSD 3-Clause License (WebRTC)

Copyright (c) 2011, The WebRTC project authors. All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
* Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
* Neither the name of Google nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

### KISS FFT

```
Copyright (c) 2003-2010 Mark Borgerding. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice,
this list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
this list of conditions and the following disclaimer in the documentation
and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its contributors
may be used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE
USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### hclust-cpp and fastcluster

```
Copyright:
  * Until package version 1.1.23: © 2011 Daniel Müllner <https://danifold.net>
  * All changes from version 1.1.24 on: © Google Inc. <https://www.google.com>
All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

  * Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
  * Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### Unicode data in utf8proc

**COPYRIGHT AND PERMISSION NOTICE**

*Copyright (c) 1991-2007 Unicode, Inc. All rights reserved. Distributed
under the Terms of Use in http://www.unicode.org/copyright.html.*

Permission is hereby granted, free of charge, to any person obtaining a
copy of the Unicode data files and any associated documentation (the "Data
Files") or Unicode software and any associated documentation (the
"Software") to deal in the Data Files or Software without restriction,
including without limitation the rights to use, copy, modify, merge,
publish, distribute, and/or sell copies of the Data Files or Software, and
to permit persons to whom the Data Files or Software are furnished to do
so, provided that (a) the above copyright notice(s) and this permission
notice appear with all copies of the Data Files or Software, (b) both the
above copyright notice(s) and this permission notice appear in associated
documentation, and (c) there is clear notice in each modified Data File or
in the Software as well as in the documentation associated with the Data
File(s) or Software that the data or software has been modified.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS
INCLUDED IN THIS NOTICE BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR
CONSEQUENTIAL DAMAGES, OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF
USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER
TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR
PERFORMANCE OF THE DATA FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.

Unicode and the Unicode logo are trademarks of Unicode, Inc., and may be
registered in some jurisdictions. All other trademarks and registered
trademarks mentioned herein are the property of their respective owners.

### Apache License 2.0

Applies to the Apache-2.0 entries above.

```
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright [yyyy] [name of copyright owner]

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```
