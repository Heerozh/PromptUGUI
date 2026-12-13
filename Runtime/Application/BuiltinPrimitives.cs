using PromptUGUI.Controls;
using PromptUGUI.Registry;

namespace PromptUGUI.Application
{
    internal static class BuiltinPrimitives
    {
        public static void Register(ControlRegistry reg)
        {
            reg.Register<Frame>("Frame", null);
            reg.Register<SafeArea>("SafeArea", null);
            reg.Register<Trigger>("Trigger", null);
            reg.Register<Show>("Show", null);
            reg.Register<Decor>("Decor", null);
            reg.Register<Animation>("Animation", null);
            reg.Register<Image>("Image", null, runtimeStateAttr: "sprite");
            reg.Register<RawImage>("RawImage", null);
            reg.Register<Icon>("Icon", null, runtimeStateAttr: "name");
            reg.Register<Text>("Text", null, defaultTextAttr: "text", runtimeStateAttr: "color");
            reg.Register<VStack>("VStack", null);
            reg.Register<HStack>("HStack", null);
            reg.Register<Grid>("Grid", null);
            reg.Register<Btn>("Btn", null, defaultTextAttr: "text", runtimeStateAttr: "hold");
            reg.Register<Toggle>("Toggle", null, defaultTextAttr: "text", runtimeStateAttr: "isOn");
            reg.Register<Tab>("Tab", null, defaultTextAttr: "text", runtimeStateAttr: "isOn");
            reg.Register<TabBar>("TabBar", null);
            reg.Register<TabMenu>("TabMenu", null);
            reg.Register<Collapsible>("Collapsible", null, runtimeStateAttr: "expanded");
            reg.Register<Pages>("Pages", null, runtimeStateAttr: "selected");
            reg.Register<Slider>("Slider", null, runtimeStateAttr: "value");
            reg.Register<Progress>("Progress", null, runtimeStateAttr: "value");
            reg.Register<Cooldown>("Cooldown", null, runtimeStateAttr: "value");
            reg.Register<Dropdown>("Dropdown", null, runtimeStateAttr: "value");
            reg.Register<ScrollList>("ScrollList", null, runtimeStateAttr: "sortBy");
            reg.Register<Scrollbar>("Scrollbar", null);
            reg.Register<Column>("Column", null, defaultTextAttr: "text");
            reg.Register<InputField>("InputField", null, defaultTextAttr: "text");
            reg.Register<Suggestions>("Suggestions", null);
            reg.Register<Popover>("Popover", null);
            reg.Register<Carousel>("Carousel", null, runtimeStateAttr: "current");
            reg.Register<Markdown>("Markdown", null, defaultTextAttr: "text");
        }
    }
}
