# FFmpeg notice

Batch Video Studio launches FFmpeg as a separate program (`ffmpeg.exe`, `ffprobe.exe`) for all
video processing. It does not link against FFmpeg.

The Windows build bundles the "win64-gpl-shared" FFmpeg build from
https://github.com/BtbN/FFmpeg-Builds, downloaded by the GitHub workflow. That build is licensed under the
GNU General Public License (GPL) version 3. Its license text is installed as `ffmpeg/LICENSE.txt`.
The FFmpeg source code is available from https://ffmpeg.org and https://github.com/BtbN/FFmpeg-Builds.

FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.
