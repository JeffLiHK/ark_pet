# FFmpeg and libvpx

ArkPet uses a separate FFmpeg executable for GIF and WebM export. This distribution contains the unmodified Windows x64 LGPL shared build of FFmpeg `n8.1.3-41-ga8029b6528` from FFmpeg Builds. The build enables LGPL version 3, uses shared FFmpeg libraries, and includes libvpx for VP8. The bundled FFmpeg executable and DLLs are in `resource/ffmpeg`.

- The license texts are in `FFmpeg-LICENSE.txt` and `FFmpeg-COPYING.GPLv3`. [FFmpeg license](https://ffmpeg.org/legal.html)
- The libvpx license and patent grant are in `libvpx-LICENSE.txt` and `libvpx-PATENTS.txt`. [libvpx](https://www.webmproject.org/code/)
- The corresponding FFmpeg and libvpx source and the build recipes are in `ffmpeg-source/`. The recipes specify the source repositories, build options and patches for third-party libraries in the FFmpeg build. Run the bundled `ffmpeg.exe -buildconf` to see its configuration. [FFmpeg source revision](https://github.com/FFmpeg/FFmpeg/tree/a8029b6528fecbcb5d99b331cfc76e6467b9bc77) · [Build recipe revision](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/d05871a37b5fc80e00714c708edec35c7b9ebfb0) · [libvpx source revision](https://github.com/webmproject/libvpx/tree/7e000a41a7727d5b9477dbbe5727431560d6a16c)
- The original binary archive has SHA-256 `372016b1248544b4ffc290ae41c9c57e6441bd0da32068ea18032a25b7b36e08`. [Original release](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-11-26-12-56)
