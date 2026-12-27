using System;
using System.Runtime.InteropServices;

namespace LoadView
{
    // The few parts of Windows' UI Automation client (UIAutomationCore, COM) that the taskbar meter uses
    // to see where the taskbar's buttons are. Declared by hand, so no interop DLL has to ship.
    //
    // A COM interface is a table of methods in a fixed order, and these declarations have to match it
    // slot for slot up to the last method called. Methods that are never called are declared only to
    // hold their slot (Slot1, Slot2, ...); their signatures do not matter. The orders are those of
    // UIAutomationClient.h, which cannot change: a published COM interface is frozen.
    internal static class Uia
    {
        public const int TreeScopeElement = 1, TreeScopeChildren = 2, TreeScopeDescendants = 4;

        public const int BoundingRectangle = 30001, ControlType = 30003, AutomationId = 30011,
            ClassName = 30012, IsOffscreen = 30022;

        public const int ButtonType = 50000, ListItemType = 50007, MenuItemType = 50011;

        public static readonly Guid ClsidCUIAutomation = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e");
    }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomation
    {
        void Slot0();   // CompareElements
        void Slot1();   // CompareRuntimeIds
        void Slot2();   // GetRootElement
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        void Slot4();   // ElementFromPoint
        void Slot5();   // GetFocusedElement
        void Slot6();   // GetRootElementBuildCache
        void Slot7();   // ElementFromHandleBuildCache
        void Slot8();   // ElementFromPointBuildCache
        void Slot9();   // GetFocusedElementBuildCache
        void Slot10();  // CreateTreeWalker
        void Slot11();  // get_ControlViewWalker
        void Slot12();  // get_ContentViewWalker
        void Slot13();  // get_RawViewWalker
        [PreserveSig] int GetRawViewCondition(out IUIAutomationCondition condition);
        void Slot15();  // get_ControlViewCondition
        void Slot16();  // get_ContentViewCondition
        [PreserveSig] int CreateCacheRequest(out IUIAutomationCacheRequest request);
        [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition condition);
        void Slot19();  // CreateFalseCondition
        [PreserveSig] int CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value,
            out IUIAutomationCondition condition);
        void Slot21();  // CreatePropertyConditionEx
        [PreserveSig] int CreateAndCondition(IUIAutomationCondition a, IUIAutomationCondition b, out IUIAutomationCondition condition);
        void Slot23();  // CreateAndConditionFromArray
        void Slot24();  // CreateAndConditionFromNativeArray
        [PreserveSig] int CreateOrCondition(IUIAutomationCondition a, IUIAutomationCondition b, out IUIAutomationCondition condition);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationElement
    {
        void Slot0();   // SetFocus
        void Slot1();   // GetRuntimeId
        void Slot2();   // FindFirst
        [PreserveSig] int FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray found);
        void Slot4();   // FindFirstBuildCache
        [PreserveSig] int FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cache,
            out IUIAutomationElementArray found);
        void Slot6();   // BuildUpdatedCache
        [PreserveSig] int GetCurrentPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object value);
        void Slot8();   // GetCurrentPropertyValueEx
        [PreserveSig] int GetCachedPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object value);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationElementArray
    {
        [PreserveSig] int GetLength(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement element);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationCondition
    {
    }

    [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationCacheRequest
    {
        [PreserveSig] int AddProperty(int property);
        void Slot1();   // AddPattern
        void Slot2();   // Clone
        void Slot3();   // get_TreeScope
        [PreserveSig] int SetTreeScope(int scope);
        void Slot5();   // get_TreeFilter
        [PreserveSig] int SetTreeFilter(IUIAutomationCondition filter);
        void Slot7();   // get_AutomationElementMode
        [PreserveSig] int SetAutomationElementMode(int mode);   // 0 = none: cached values only, no live element
    }
}
