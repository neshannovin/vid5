# Batch Video Studio 2

Windows desktop app (C# / WPF, .NET 8) that keeps the top of many videos and replaces the bottom
region with your own clips. The region is detected per video and edited for all videos at once, or
for a single video with Ctrl + drag. Exports run in parallel with hardware encoders (NVENC / Quick Sync / AMF).

Push to GitHub: the workflow in `.github/workflows` builds `BatchVideoStudio-Setup-x.y.z.exe`.

Full guide in Persian: [README_FA.md](README_FA.md)
