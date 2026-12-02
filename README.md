<a href="https://github.com/afshin29/WinUI.Elmsih">
  <img src="banner.png" alt="WinUI.Elmsih hero image" />
</a>

<h1 align="center">WinUI.Elmish</h1>

<p align="center">
  <a href="https://www.nuget.org/packages/WinUI.Elmish">
    <img src="https://img.shields.io/nuget/v/WinUI.Elmish" alt="NuGet Version">
  </a>
  <a href="https://www.nuget.org/packages/WinUI.Elmish">
    <img src="https://img.shields.io/nuget/dt/WinUI.Elmish" alt="NuGet Downloads">
  </a>
</p>

WinUI is a modern desktop framework for Windows 11 (and latest versions of Windows 10). This project is an Elmish implementation for WinUI with the amazing F# programming language.
The implementation is directly tied to WinUI itself without any unnecessary abstractions, which makes the project easier to understand and maintain.
 WinUI.Elmish is just a wrapper around the WinUI itself with no more or less features. However, some issues do exist because WinUI heavily favors XAML over code-first approach.
Before using this library, make yourself comfortable with the Elmish architecture and WinUI.

- [Elmish project](https://elmish.github.io/elmish/)
- [The Elmish Book](https://zaid-ajaj.github.io/the-elmish-book/#/) by Zaid Ajaj
- [WinUI docs](https://learn.microsoft.com/en-us/windows/apps/get-started/)
- [WinUI Gallery](https://apps.microsoft.com/detail/9P3JFPWWDZRC?hl=en-us&gl=AE&ocid=pdpshare) app

---

A brief introduction to the project is available [here](./documentation.md).

The projects relies on the WinUI experimental release channel because of the following features:
 - Code-First DataTemplate creation
 - Code-First theme binding

As of version 2.7.1 these two features on the stable channel are only possible via XAML.

### Setup

```
dotnet new install WinUI.Elmish.Template
dotnet new winui-elmish -n MyApp
cd .\MyApp
dotnet restore
```

### Showcase

There is a bootable USB creator app in the showcase folder that you can run and investigate. If you want to actually 
use it to flash USB sticks, first build it in the "Release" mode, and then run it as administrator.

![USB_app_demo](./USB_Creator_demo.gif)