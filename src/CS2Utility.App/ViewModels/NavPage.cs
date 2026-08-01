using CommunityToolkit.Mvvm.ComponentModel;

namespace CS2Utility.ViewModels;

/// <summary>Một mục điều hướng ở sidebar: tiêu đề, icon (glyph Segoe MDL2) và ViewModel của trang.</summary>
public sealed record NavPage(string Title, string Glyph, ObservableObject ViewModel);
