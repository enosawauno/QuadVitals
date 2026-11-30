using System.Reflection;

// Assembly metadata for every managed binary in the product (Core / UI / Settings / Agent).
// The value comes from QuadVitals.Core.ProductVersion, so the About page, the feedback metadata
// and the file properties cannot disagree; each build script compiles this file in by path.
//
// File properties are what update checks, support tools and allow-listing read. A binary with an
// empty Company/Product/Description cannot be told apart from a repack, so the identity lives
// here once instead of in five project files that can drift.
[assembly: AssemblyTitle("QuadVitals")]
[assembly: AssemblyProduct("QuadVitals")]
[assembly: AssemblyCompany("ENOSAWA")]
[assembly: AssemblyDescription("Windows 10 taskbar system monitor")]
[assembly: AssemblyCopyright("Copyright (c) 2026 ENOSAWA")]
[assembly: AssemblyVersion(QuadVitals.Core.ProductVersion.SemVer)]
[assembly: AssemblyFileVersion(QuadVitals.Core.ProductVersion.SemVer)]
[assembly: AssemblyInformationalVersion(QuadVitals.Core.ProductVersion.SemVer)]
