# Vosk runtime files in the Windows installer

The Windows x64 build copies the native files from Vosk 0.3.38. These include two GCC runtime DLLs and one MinGW-w64 threading DLL. This inventory covers those three files only. Recheck the binaries whenever the Vosk package or build changes.

## Verified matches

The DLLs in the application match the following Debian packages byte for byte. The two GCC DLLs come from the **8.3-posix** directory. The win32 variants in the same packages have different hashes.

| File in the application | Matching binary package | SHA-256 of the DLL |
| --- | --- | --- |
| `libgcc_s_seh-1.dll` | [gcc-mingw-w64-x86-64 8.3.0-6+21.3~deb10u2](https://archive.debian.org/debian/pool/main/g/gcc-mingw-w64/gcc-mingw-w64-x86-64_8.3.0-6+21.3~deb10u2_amd64.deb) | `e16de83d48247cde2581ec36279102dda00b7d7b36558cad72164e3c4caae0a4` |
| `libstdc++-6.dll` | [g++-mingw-w64-x86-64 8.3.0-6+21.3~deb10u2](https://archive.debian.org/debian/pool/main/g/gcc-mingw-w64/g++-mingw-w64-x86-64_8.3.0-6+21.3~deb10u2_amd64.deb) | `1766f6e252410086c26400ab085e017e7ad5e8993f3d19dda87a13a1e978f0a2` |
| `libwinpthread-1.dll` | [mingw-w64-x86-64-dev 6.0.0-3](https://archive.debian.org/debian/pool/main/m/mingw-w64/mingw-w64-x86-64-dev_6.0.0-3_all.deb) | `5b60907df42009f1ba437e7f2a6278651be97f4993869105d8a31086138e4570` |

## Getting the corresponding source

Download the source descriptors, archives and patches below directly from the Debian archive. Each `.dsc` file lists checksums for its source files. For the cross-build, see `debian/README.source`, `debian/rules` and the patch series in the gcc-mingw-w64 archive. Those rules use Debian's gcc-8-source package and the MinGW-w64 development files.

| Source package | Source and build files |
| --- | --- |
| [gcc-8 8.3.0-6](https://archive.debian.org/debian/pool/main/g/gcc-8/gcc-8_8.3.0-6.dsc) | [Original source](https://archive.debian.org/debian/pool/main/g/gcc-8/gcc-8_8.3.0.orig.tar.gz) and [Debian patch](https://archive.debian.org/debian/pool/main/g/gcc-8/gcc-8_8.3.0-6.diff.gz) |
| [gcc-mingw-w64 21.3~deb10u2](https://archive.debian.org/debian/pool/main/g/gcc-mingw-w64/gcc-mingw-w64_21.3~deb10u2.dsc) | [Cross-build packaging and rules](https://archive.debian.org/debian/pool/main/g/gcc-mingw-w64/gcc-mingw-w64_21.3~deb10u2.tar.xz) |
| [mingw-w64 6.0.0-3](https://archive.debian.org/debian/pool/main/m/mingw-w64/mingw-w64_6.0.0-3.dsc) | [Original source](https://archive.debian.org/debian/pool/main/m/mingw-w64/mingw-w64_6.0.0.orig.tar.bz2) and [Debian packaging](https://archive.debian.org/debian/pool/main/m/mingw-w64/mingw-w64_6.0.0-3.debian.tar.xz) |

## Distributing a Windows build

The [GCC Runtime Library Exception FAQ](https://www.gnu.org/licenses/gcc-exception-3.1-faq.html) explains how the exception applies to eligible combinations. VoiceControl includes the GPLv3 and GCC Runtime Library Exception texts and the separate winpthreads notices under `licenses`. The packaging script checks the hashes above before creating an installer.

Put the direct source links next to the installer on each release page. Check their availability while the binaries are distributed and retain a private fallback copy. If the archive becomes unavailable, provide equivalent access to the matching sources at no extra charge and update the directions. See [GPLv3 section 6(d)](https://opensource.org/license/gpl-3.0).
