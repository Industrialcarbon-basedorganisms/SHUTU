using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;

namespace TiaOpennessMcp
{
    /// <summary>
    /// 依据 Siemens 官方手册 6.4.2 与 SW.PlcBlocks.LADFBD_v4.xsd 架构，
    /// 构造 LAD（梯形图）块的 Openness(SimaticML) XML，并通过 BlockGroup.Blocks.Import() 导入。
    ///
    /// 关键结构（取自真实导出的 LAD 块）：
    ///   - 每个网络是 &lt;SW.Blocks.CompileUnit CompositionName="CompileUnits"&gt;，
    ///     其 AttributeList 内含 &lt;NetworkSource&gt;&lt;FlgNet xmlns=".../NetworkSource/FlgNet/v4"&gt;。
    ///   - FlgNet 由 &lt;Parts&gt;（Access/Part/Call）和 &lt;Wires&gt; 组成；
    ///     连线通过每个 Pin 的 UId 引用把元件的引脚(Pin)串起来。
        ///   - 触点/线圈用 &lt;Part Name="Contact"&gt; / &lt;Part Name="Coil"&gt;，常闭/取反线圈加子元素
        ///     &lt;Negated Name="operand" /&gt;（已对照真实导出样本确认，非 PContact/NContact/NegCoil）。
        ///     指令盒用 &lt;Part Name="Move"&gt; 等，变量是 &lt;Access&gt;，调用 FB/FC 是 &lt;Call&gt;&lt;CallInfo&gt;。
    ///   - UId 在每个网络(FlgNet)内部自洽即可，真实导出从 21 起编号。
    /// </summary>
    public static class LadXmlBuilder
    {
        // 文档声明的 Engineering 版本跟随实际加载的 Openness 内核（第 0 步修复：
        // 硬编码 V18 会让 V16/V17 环境拒收导入，新进老不行、老进新可以）。
        private static string EngineeringVersion => OpennessVersionPreference.EngineeringVersionString;
        private const string FlgNetNs = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4";
        // Interface 命名空间随 TIA 版本变化（V16 真实导出样本 FB_Sample_Basic.xml 确认为 v4，
        // V18 真实导出为 v5）：≤V16 用 v4，V17+ 用 v5。硬编码 v5 会被 V16 导入拒收。
        private static string InterfaceNs
        {
            get
            {
                var v = OpennessVersionPreference.LoadedVersion ?? OpennessVersionPreference.Target;
                int major = v.HasValue ? v.Value.major : 18;
                return major <= 16
                    ? "http://www.siemens.com/automation/Openness/SW/Interface/v4"
                    : "http://www.siemens.com/automation/Openness/SW/Interface/v5";
            }
        }

        // ---- 模型 -------------------------------------------------------------

        public class LadAddress
        {
            public bool Literal;
            public string LiteralType;   // 例如 Byte / Int / DInt / Real / Bool / Word
            public string LiteralValue;
            public bool Local;           // true => Scope=LocalVariable(#接口变量)；false => 全局变量
            public List<string> Path = new List<string>(); // 符号路径，例如 ["DB1","x"] 或 ["Start"]
        }

        public abstract class LadElement
        {
            public abstract string Kind { get; }
        }

        public class LadContact : LadElement
        {
            public override string Kind => "contact";
            public bool NormallyOpen = true;     // false => NContact(常闭)
            public LadAddress Address;
        }

        public class LadCoil : LadElement
        {
            public override string Kind => "coil";
            public bool Negated;                 // true => NegCoil(取反线圈)
            public LadAddress Address;
        }

        public class LadMove : LadElement
        {
            public override string Kind => "move";
            public LadAddress Source;
            public LadAddress Dest;
        }

        public class LadBox : LadElement
        {
            public override string Kind => "box";
            public string Name;                  // 指令盒标识，例如 Add / Mul / Move
            public List<LadPin> Pins = new List<LadPin>(); // 命名引脚 -> 地址
        }

        public class LadPin
        {
            public string Pin;                   // 例如 in1 / in2 / out
            public LadAddress Address;
        }

        public class LadCall : LadElement
        {
            public override string Kind => "call";
            public string BlockType;             // FB / FC
            public string BlockName;
            public string InstanceDb;           // 仅 FB 需要（背景数据块名）
            // 工艺指令（Modbus_Master 等）按 Part+Version+Instance 形式生成（真实导出样本确认）。
            // 当 Instruction=true 时，按 <Part Name=BlockName Version><Instance> 生成，
            // 而非 <Call><CallInfo>。Pins 为指令的命名引脚（REQ/MB_ADDR/DONE 等）。
            public bool Instruction;
            public string Version;              // 工艺指令版本，如 "5.1"
            public List<LadPin> Pins = new List<LadPin>();
            // 可选比较条件：当与工艺指令配合时（如 Step==1 触发 Modbus_Master），
            // 生成 Eq 比较指令，其 out 接到本指令的 ConditionReq 引脚（默认 REQ）。
            // 电源由 Powerrail 同时驱动比较指令(pre)和工艺指令(en)（样本网络4 模式）。
            public string ConditionOp;          // Eq/Ne/Gt/Lt/Ge/Le；为空则无条件
            public string ConditionType = "USInt"; // 比较指令 SrcType 模板值
            public LadAddress ConditionIn1;     // 比较操作数1
            public LadAddress ConditionIn2;     // 比较操作数2
            public string ConditionReq = "REQ"; // 比较结果接入的工艺指令引脚名
        }

        /// <summary>
        /// 独立比较指令（Eq/Ne/Gt/Lt/Ge/Le）。真实导出样本（OB124）确认格式：
        ///   &lt;Part Name="Eq"&gt;&lt;TemplateValue Name="SrcType" Type="Type"&gt;USInt&lt;/TemplateValue&gt;&lt;/Part&gt;
        /// 引脚 in1/in2 为比较操作数，out 为结果（接电源链）；模板参数 SrcType 指定数据类型。
        /// 电源流：pre(使能) → in1/in2 → out。
        /// </summary>
        public class LadCompare : LadElement
        {
            public override string Kind => "compare";
            public string Op;                   // Eq / Ne / Gt / Lt / Ge / Le
            public string DataType = "Int";     // SrcType 模板值（USInt/Int/DInt/Real...）
            public LadAddress In1;
            public LadAddress In2;
        }

        /// <summary>
        /// 并联支路：多条支路并行（每条支路本身是一串串联元件，可再嵌套并联）。
        /// 对应真实导出的 &lt;Part Name="O"&gt;（Cardinality = 支路数），各支路末端接到 O 的 in1/in2/...，
        /// O 的 out 流向下一个元件。起保停电路中“启动触点 || 自保触点”即用此表示。
        /// </summary>
        public class LadParallel : LadElement
        {
            public override string Kind => "parallel";
            public List<List<LadElement>> Branches = new List<List<LadElement>>();
        }

        public class LadNetwork
        {
            public string Title;
            public List<LadElement> Elements = new List<LadElement>();
        }

        public class LadMember
        {
            public string Name;
            public string Datatype;
            public string DefaultValue;
            public string Comment;
        }

        // ---- 构造入口 ---------------------------------------------------------

        public static string BuildLadBlock(string blockType, string name, int? number,
            Dictionary<string, List<LadMember>> interfaceSections,
            List<LadNetwork> networks, string title, string comment, string author)
        {
            blockType = (blockType ?? "FB").ToUpper();
            if (blockType != "FB" && blockType != "FC" && blockType != "OB")
                throw new ArgumentException("blockType 必须是 FB / FC / OB，收到: " + blockType);

            var sections = interfaceSections;
            if (sections == null || sections.Count == 0)
                sections = DefaultSections(blockType);
            else
            {
                // D4 关键补充修复：当用户提供了 interface 但只含部分 Section 时，
                // 必须补全该 blockType 要求的全部标准 Section（缺失的用空 Section 填充），
                // 否则 TIA Import 会因缺少 InOut/Static/Temp/Constant/Return 等段而报
                // “发生一个或多个错误”。与真实导出结构对齐（参考电机控制.xml）。
                var required = DefaultSections(blockType);
                foreach (var kv in required)
                {
                    if (!sections.ContainsKey(kv.Key))
                        sections[kv.Key] = kv.Value;
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine(@"<?xml version=""1.0"" encoding=""utf-8""?>");
            sb.AppendLine("<Document>");
            sb.AppendLine("  <Engineering version=\"" + EngineeringVersion + "\" />");
            sb.AppendLine(DocumentInfo());
            sb.AppendLine("  <SW.Blocks." + blockType + " ID=\"0\">");
            sb.AppendLine("    <AttributeList>");

            // 接口（Interface/Sections 需要 xmlns 命名空间声明，且版本必须与目标 TIA 匹配，否则 Blocks.Import 会报错）
            sb.AppendLine("      <Interface><Sections xmlns=\"" + InterfaceNs + "\">");
            foreach (var kv in sections)
            {
                var members = kv.Value ?? new List<LadMember>();
                if (members.Count == 0)
                {
                    sb.AppendLine("        <Section Name=\"" + Escape(kv.Key) + "\" />");
                }
                else
                {
                    sb.AppendLine("        <Section Name=\"" + Escape(kv.Key) + "\">");
                    foreach (var m in members)
                    {
                        sb.Append("          <Member Name=\"" + Escape(m.Name) + "\" Datatype=\"" + Escape(m.Datatype) + "\"");
                        bool hasDefault = !string.IsNullOrWhiteSpace(m.DefaultValue);
                        bool hasComment = !string.IsNullOrWhiteSpace(m.Comment);
                        if (hasDefault || hasComment)
                        {
                            sb.AppendLine(">");
                            // DefaultValue 放在 AttributeList 内（Interface v5 schema 约定）
                            if (hasDefault)
                            {
                                sb.AppendLine("            <AttributeList>");
                                sb.AppendLine("              <DefaultValue>" + Escape(m.DefaultValue) + "</DefaultValue>");
                                sb.AppendLine("            </AttributeList>");
                            }
                            // Comment 是 Member 的直接子元素，用 MultiLanguageText 包装（非 AttributeList）
                            if (hasComment)
                            {
                                sb.AppendLine("            <Comment>");
                                sb.AppendLine("              <MultiLanguageText Lang=\"zh-CN\">" + Escape(m.Comment) + "</MultiLanguageText>");
                                sb.AppendLine("            </Comment>");
                            }
                            sb.AppendLine("          </Member>");
                        }
                        else
                        {
                            sb.AppendLine(" />");
                        }
                    }
                    sb.AppendLine("        </Section>");
                }
            }
            sb.AppendLine("      </Sections></Interface>");

            sb.AppendLine("      <MemoryLayout>Optimized</MemoryLayout>");
            sb.AppendLine("      <Name>" + Escape(name) + "</Name>");
            sb.AppendLine("      <Namespace />");
            if (number.HasValue)
                sb.AppendLine("      <Number>" + number.Value + "</Number>");
            sb.AppendLine("      <ProgrammingLanguage>LAD</ProgrammingLanguage>");
            if (blockType == "OB")
                sb.AppendLine("      <SecondaryType>ProgramCycle</SecondaryType>");
            // 注意（D4 根因修复）：V18 的 Blocks.Import 不支持在 AttributeList 中写入
            // HeaderAuthor / HeaderName / HeaderComment 属性——会报
            // "The 'HeaderComment' attribute ... is not supported"。
            // 块的 Comment/Title 必须通过下方 ObjectList 中的 MultilingualText 容器表达
            // （与真实导出结构一致，参考电机控制.xml）。author/title/comment 参数
            // 的文本已写入对应的 MultilingualText 节点。
            sb.AppendLine("      <SetENOAutomatically>false</SetENOAutomatically>");
            sb.AppendLine("    </AttributeList>");

            // 对象列表：每个网络一个 CompileUnit + 块级 Comment/Title MultilingualText。
            // 关键（D4 修复）：所有块类型(FB/FC/OB)的 ObjectList 都必须包含块级 Comment 和 Title 两个
            // MultilingualText 容器，与 AttributeList 中的 HeaderComment/HeaderName 配对。
            // 若仅写入 Header* 属性而 ObjectList 缺少对应 MultilingualText，TIA Import 会报
            // “发生一个或多个错误”（已对照真实导出的 FC 块“电机控制.xml”确认该结构为必需）。
            sb.AppendLine("    <ObjectList>");
            int id = 1; // 全局对象 ID 计数器（CompileUnit 与 MultilingualText 共用，保证唯一）
            // 块级注释（与真实导出一致：每个块都含 Comment + Title 两个 MultilingualText）
            sb.AppendLine("      <MultilingualText ID=\"" + (id++) + "\" CompositionName=\"Comment\">");
            sb.AppendLine("        <ObjectList>");
            sb.AppendLine("          <MultilingualTextItem ID=\"" + (id++) + "\" CompositionName=\"Items\">");
            sb.AppendLine("            <AttributeList>");
            sb.AppendLine("              <Culture>zh-CN</Culture>");
            sb.AppendLine("              <Text>" + Escape(comment) + "</Text>");
            sb.AppendLine("            </AttributeList>");
            sb.AppendLine("          </MultilingualTextItem>");
            sb.AppendLine("        </ObjectList>");
            sb.AppendLine("      </MultilingualText>");
            // 块级标题
            sb.AppendLine("      <MultilingualText ID=\"" + (id++) + "\" CompositionName=\"Title\">");
            sb.AppendLine("        <ObjectList>");
            sb.AppendLine("          <MultilingualTextItem ID=\"" + (id++) + "\" CompositionName=\"Items\">");
            sb.AppendLine("            <AttributeList>");
            sb.AppendLine("              <Culture>zh-CN</Culture>");
            sb.AppendLine("              <Text>" + Escape(title) + "</Text>");
            sb.AppendLine("            </AttributeList>");
            sb.AppendLine("          </MultilingualTextItem>");
            sb.AppendLine("        </ObjectList>");
            sb.AppendLine("      </MultilingualText>");
            foreach (var net in networks ?? new List<LadNetwork>())
            {
                AppendCompileUnit(sb, ref id, net);
            }
            sb.AppendLine("    </ObjectList>");

            sb.AppendLine("  </SW.Blocks." + blockType + ">");
            sb.AppendLine("</Document>");
            return sb.ToString();
        }

        // ---- 网络（CompileUnit）---------------------------------------------

        private static void AppendCompileUnit(StringBuilder sb, ref int id, LadNetwork net)
        {
            sb.AppendLine("      <SW.Blocks.CompileUnit ID=\"" + (id++) + "\" CompositionName=\"CompileUnits\">");
            sb.AppendLine("        <AttributeList>");
            if (net.Elements == null || net.Elements.Count == 0)
            {
                sb.AppendLine("          <NetworkSource />");
            }
            else
            {
                sb.AppendLine("          <NetworkSource><FlgNet xmlns=\"" + FlgNetNs + "\">");
                BuildFlgNet(sb, net.Elements);
                sb.AppendLine("</FlgNet></NetworkSource>");
            }
            sb.AppendLine("          <ProgrammingLanguage>LAD</ProgrammingLanguage>");
            sb.AppendLine("        </AttributeList>");
            sb.AppendLine("        <ObjectList>");
            // 注释（空）
            sb.AppendLine("          <MultilingualText ID=\"" + (id++) + "\" CompositionName=\"Comment\">");
            sb.AppendLine("            <ObjectList>");
            sb.AppendLine("              <MultilingualTextItem ID=\"" + (id++) + "\" CompositionName=\"Items\">");
            sb.AppendLine("                <AttributeList><Culture>zh-CN</Culture><Text /></AttributeList>");
            sb.AppendLine("              </MultilingualTextItem>");
            sb.AppendLine("            </ObjectList>");
            sb.AppendLine("          </MultilingualText>");
            // 标题
            sb.AppendLine("          <MultilingualText ID=\"" + (id++) + "\" CompositionName=\"Title\">");
            sb.AppendLine("            <ObjectList>");
            sb.AppendLine("              <MultilingualTextItem ID=\"" + (id++) + "\" CompositionName=\"Items\">");
            sb.AppendLine("                <AttributeList><Culture>zh-CN</Culture><Text>" + Escape(net.Title) + "</Text></AttributeList>");
            sb.AppendLine("              </MultilingualTextItem>");
            sb.AppendLine("            </ObjectList>");
            sb.AppendLine("          </MultilingualText>");
            sb.AppendLine("        </ObjectList>");
            sb.AppendLine("      </SW.Blocks.CompileUnit>");
        }

        // ---- FlgNet 内容（Parts + Wires）------------------------------------

        private static void BuildFlgNet(StringBuilder sb, List<LadElement> elements)
        {
            int uid = 21; // 每个网络内 UId 从 21 起（与真实导出一致）
            var accesses = new StringBuilder(); // Access 节点必须排在 Parts 之前（真实导出约定）
            var parts = new StringBuilder();
            var wires = new StringBuilder();

            BuildSeries(elements, ref uid, accesses, parts, wires, true);

            sb.AppendLine("  <Parts>");
            sb.Append(accesses.ToString());
            sb.Append(parts.ToString());
            sb.AppendLine("  </Parts>");
            sb.AppendLine("  <Wires>");
            sb.Append(wires.ToString());
            sb.AppendLine("  </Wires>");
        }

        /// <summary>
        /// 构建一串“串联”元件（支持其中嵌有并联）。返回该串联链两端的电源引脚信息，
        /// 供上层继续串联。并联(LadParallel)会生成 &lt;Part Name="O"&gt;，并把各支路末端接到 O 的 in1/in2/...，
        /// O 的 out 作为整条链的右端；左端以 LeftFanOut 描述需要扇入到各支路首元件的 in。
        /// </summary>
        private static BuiltNode BuildSeries(List<LadElement> chain, ref int uid,
            StringBuilder accesses, StringBuilder parts, StringBuilder wires, bool topLevel)
        {
            if (chain == null || chain.Count == 0)
                return null;

            var nodes = new List<BuiltNode>();
            foreach (var e in chain)
                nodes.Add(BuildElement(e, ref uid, accesses, parts, wires));

            for (int i = 0; i < nodes.Count; i++)
            {
                var cur = nodes[i];
                if (i == 0)
                {
                    // 仅顶层网络的首元件才接左母线；嵌套在并联支路中的首元件由外层并联负责扇入
                    if (topLevel)
                    {
                        if (cur.LeftFanOut != null)
                            WirePowerrailToTargets(cur.LeftFanOut, ref uid, wires);
                        else if (!string.IsNullOrEmpty(cur.LeftPin))
                            WirePowerrailTo(cur.Uid, cur.LeftPin, cur.ExtraPowerrail, ref uid, wires);
                    }
                }
                else
                {
                    var prev = nodes[i - 1];
                    if (string.IsNullOrEmpty(prev.RightPin))
                        continue; // 前一个是末端元件（如线圈），不应再有后继
                    if (cur.LeftFanOut != null)
                        WireFanOut(prev.Uid, prev.RightPin, cur.LeftFanOut, ref uid, wires);
                    else if (!string.IsNullOrEmpty(cur.LeftPin))
                        WireSimple(prev.Uid, prev.RightPin, cur.Uid, cur.LeftPin, ref uid, wires);
                }
            }

            var first = nodes[0];
            var last = nodes[nodes.Count - 1];
            return new BuiltNode
            {
                Uid = last.Uid,
                LeftPin = first.LeftPin,
                LeftFanOut = first.LeftFanOut,
                RightPin = last.RightPin
            };
        }

        // 左母线 -> 单个元件输入（可选附带额外引脚，如比较指令的 pre 与工艺指令 en 共享一条 Powerrail Wire）
        private static void WirePowerrailTo(int uidTo, string pin, PinRef extra, ref int uid, StringBuilder wires)
        {
            int w = uid++;
            wires.AppendLine("  <Wire UId=\"" + w + "\">");
            wires.AppendLine("    <Powerrail />");
            wires.AppendLine("    <NameCon UId=\"" + uidTo + "\" Name=\"" + pin + "\" />");
            if (extra != null)
                wires.AppendLine("    <NameCon UId=\"" + extra.UId + "\" Name=\"" + extra.Pin + "\" />");
            wires.AppendLine("  </Wire>");
        }

        // 左母线 -> 多个目标（并联支路首元件的 in 扇入）
        private static void WirePowerrailToTargets(List<PinRef> targets, ref int uid, StringBuilder wires)
        {
            int w = uid++;
            wires.AppendLine("  <Wire UId=\"" + w + "\">");
            wires.AppendLine("    <Powerrail />");
            foreach (var t in targets)
                wires.AppendLine("    <NameCon UId=\"" + t.UId + "\" Name=\"" + t.Pin + "\" />");
            wires.AppendLine("  </Wire>");
        }

        // 单个元件输出 -> 单个元件输入
        private static void WireSimple(int fromUid, string fromPin, int toUid, string toPin, ref int uid, StringBuilder wires)
        {
            int w = uid++;
            wires.AppendLine("  <Wire UId=\"" + w + "\">");
            wires.AppendLine("    <NameCon UId=\"" + fromUid + "\" Name=\"" + fromPin + "\" />");
            wires.AppendLine("    <NameCon UId=\"" + toUid + "\" Name=\"" + toPin + "\" />");
            wires.AppendLine("  </Wire>");
        }

        // 单个元件输出 -> 多个目标（前级输出扇入到并联各支路首元件的 in）
        private static void WireFanOut(int fromUid, string fromPin, List<PinRef> targets, ref int uid, StringBuilder wires)
        {
            int w = uid++;
            wires.AppendLine("  <Wire UId=\"" + w + "\">");
            wires.AppendLine("    <NameCon UId=\"" + fromUid + "\" Name=\"" + fromPin + "\" />");
            foreach (var t in targets)
                wires.AppendLine("    <NameCon UId=\"" + t.UId + "\" Name=\"" + t.Pin + "\" />");
            wires.AppendLine("  </Wire>");
        }

        // 引脚引用（UId + 引脚名），用于并联时把电源扇入到各支路首元件。
        // 用普通类而非值元组，以兼容 .NET Framework。
        private class PinRef
        {
            public int UId;
            public string Pin;
        }

        private class BuiltNode
        {
            public int Uid;                   // 代表该串联链“末端”的元件（用于接到下一个元件）；并联时为 O 的 UId
            public string LeftPin;            // 电源流入引脚（普通元件）
            public List<PinRef> LeftFanOut;   // 并联：电源需扇入到各支路首元件的 in
            public string RightPin;           // 电源流出引脚（末端元件可为空）
            // 额外需接左母线的引脚（如比较指令驱动工艺指令时，Eq 的 pre 与工艺指令 en 共享一条 Powerrail Wire）
            public PinRef ExtraPowerrail;
        }

        private static BuiltNode BuildElement(LadElement e, ref int uid,
            StringBuilder accesses, StringBuilder parts, StringBuilder wires)
        {
            if (e is LadContact c)
            {
                int u = uid++;
                // 真实导出：无论常开/常闭，Part 名都是 "Contact"；
                // 常闭靠子元素 <Negated Name="operand" /> 表达（已对照真实导出样本确认）。
                if (c.NormallyOpen)
                    parts.AppendLine("    <Part Name=\"Contact\" UId=\"" + u + "\" />");
                else
                    parts.AppendLine("    <Part Name=\"Contact\" UId=\"" + u + "\"><Negated Name=\"operand\" /></Part>");
                WireAddress(c.Address, u, "operand", ref uid, accesses, wires);
                return new BuiltNode { Uid = u, LeftPin = "in", RightPin = "out" };
            }
            if (e is LadCoil coil)
            {
                int u = uid++;
                // 真实导出：线圈 Part 名为 "Coil"，取反同样用 <Negated Name="operand" />。
                // 线圈有两个独立引脚：电源流接 "in"，地址接 "operand"（二者分属不同 Wire，不得共线）。
                if (coil.Negated)
                    parts.AppendLine("    <Part Name=\"Coil\" UId=\"" + u + "\"><Negated Name=\"operand\" /></Part>");
                else
                    parts.AppendLine("    <Part Name=\"Coil\" UId=\"" + u + "\" />");
                WireAddress(coil.Address, u, "operand", ref uid, accesses, wires);
                return new BuiltNode { Uid = u, LeftPin = "in", RightPin = null };
            }
            if (e is LadMove mv)
            {
                int u = uid++;
                parts.AppendLine("    <Part Name=\"Move\" UId=\"" + u + "\" DisabledENO=\"true\">");
                parts.AppendLine("      <TemplateValue Name=\"Card\" Type=\"Cardinality\">1</TemplateValue>");
                parts.AppendLine("    </Part>");
                WireAddress(mv.Source, u, "in", ref uid, accesses, wires);
                WireAddress(mv.Dest, u, "out1", ref uid, accesses, wires);
                return new BuiltNode { Uid = u, LeftPin = "en", RightPin = "eno" };
            }
            if (e is LadBox box)
            {
                int u = uid++;
                // IEC 定时器/计数器（TON/TOF/TP/TONR/CTU/CTD/CTUD）需要 time_type/counter_type 模板参数
                bool isIecTimer = box.Name == "TON" || box.Name == "TOF" || box.Name == "TP" || box.Name == "TONR";
                bool isIecCounter = box.Name == "CTU" || box.Name == "CTD" || box.Name == "CTUD";
                if (box.Name == "Move" || box.Name == "S_Move")
                {
                    parts.AppendLine("    <Part Name=\"" + Escape(box.Name) + "\" UId=\"" + u + "\" DisabledENO=\"true\">");
                    parts.AppendLine("      <TemplateValue Name=\"Card\" Type=\"Cardinality\">1</TemplateValue>");
                    parts.AppendLine("    </Part>");
                }
                else if (isIecTimer)
                {
                    parts.AppendLine("    <Part Name=\"" + Escape(box.Name) + "\" UId=\"" + u + "\">");
                    parts.AppendLine("      <TemplateValue Name=\"time_type\" Type=\"Type\">IEC_TIMER</TemplateValue>");
                    parts.AppendLine("    </Part>");
                }
                else if (isIecCounter)
                {
                    parts.AppendLine("    <Part Name=\"" + Escape(box.Name) + "\" UId=\"" + u + "\">");
                    parts.AppendLine("      <TemplateValue Name=\"counter_type\" Type=\"Type\">IEC_COUNTER</TemplateValue>");
                    parts.AppendLine("    </Part>");
                }
                else
                {
                    parts.AppendLine("    <Part Name=\"" + Escape(box.Name) + "\" UId=\"" + u + "\" />");
                }
                foreach (var p in box.Pins)
                    WireAddress(p.Address, u, p.Pin, ref uid, accesses, wires);
                return new BuiltNode { Uid = u, LeftPin = "en", RightPin = "eno" };
            }
            if (e is LadCall call)
            {
                if (call.Instruction)
                {
                    // 工艺指令（Modbus_Master/Modbus_Comm_Load 等）：Part + Version + Instance 形式
                    // （真实导出样本 OB124 确认，非 Call/CallInfo）。
                    int u = uid++;
                    // 可选比较条件：先生成 Eq 指令（样本网络4 模式）
                    int cmpUid = -1;
                    if (!string.IsNullOrWhiteSpace(call.ConditionOp))
                    {
                        cmpUid = uid++;
                        parts.AppendLine("    <Part Name=\"" + Escape(call.ConditionOp) + "\" UId=\"" + cmpUid + "\">");
                        parts.AppendLine("      <TemplateValue Name=\"SrcType\" Type=\"Type\">" + Escape(call.ConditionType ?? "USInt") + "</TemplateValue>");
                        parts.AppendLine("    </Part>");
                        WireAddress(call.ConditionIn1, cmpUid, "in1", ref uid, accesses, wires);
                        WireAddress(call.ConditionIn2, cmpUid, "in2", ref uid, accesses, wires);
                    }
                    parts.Append("    <Part Name=\"" + Escape(call.BlockName) + "\"");
                    if (!string.IsNullOrWhiteSpace(call.Version))
                        parts.Append(" Version=\"" + Escape(call.Version) + "\"");
                    parts.AppendLine(" UId=\"" + u + "\">");
                    // 背景数据块（Instance）
                    if (!string.IsNullOrWhiteSpace(call.InstanceDb))
                    {
                        int iu = uid++;
                        parts.AppendLine("      <Instance Scope=\"GlobalVariable\" UId=\"" + iu + "\">");
                        parts.AppendLine("        <Component Name=\"" + Escape(StripQuotes(call.InstanceDb)) + "\" />");
                        parts.AppendLine("      </Instance>");
                    }
                    parts.AppendLine("    </Part>");
                    // 命名引脚（REQ/MB_ADDR/DONE/ERROR/STATUS 等）
                    foreach (var p in call.Pins)
                        WireAddress(p.Address, u, p.Pin, ref uid, accesses, wires);
                    // 比较条件：Eq.out → 工艺指令的 ConditionReq 引脚(默认REQ)
                    if (cmpUid >= 0)
                        WireSimple(cmpUid, "out", u, call.ConditionReq ?? "REQ", ref uid, wires);
                    // 电源：Powerrail 同时驱动 工艺指令.en（样本模式）
                    return new BuiltNode
                    {
                        Uid = u,
                        LeftPin = "en",
                        RightPin = "eno",
                        // 比较指令需要额外的 pre 电源（与 en 共享同一条 Powerrail Wire）
                        ExtraPowerrail = cmpUid >= 0 ? new PinRef { UId = cmpUid, Pin = "pre" } : null
                    };
                }
                // 普通块调用（Call/CallInfo）
                int cu = uid++;
                parts.AppendLine("    <Call UId=\"" + cu + "\">");
                parts.Append("      <CallInfo Name=\"" + Escape(call.BlockName) + "\" BlockType=\"" + Escape(call.BlockType) + "\"");
                if (call.BlockType == "FB" && !string.IsNullOrWhiteSpace(call.InstanceDb))
                {
                    int iu = uid++;
                    parts.AppendLine(">");
                    parts.AppendLine("        <Instance Scope=\"GlobalVariable\" UId=\"" + iu + "\">");
                    parts.AppendLine("          <Component Name=\"" + Escape(StripQuotes(call.InstanceDb)) + "\" />");
                    parts.AppendLine("        </Instance>");
                    parts.AppendLine("      </CallInfo>");
                }
                else
                {
                    parts.AppendLine(" />");
                }
                parts.AppendLine("    </Call>");
                return new BuiltNode { Uid = cu, LeftPin = "en", RightPin = "eno" };
            }
            if (e is LadCompare cmp)
            {
                // 比较指令：Eq/Ne/Gt/Lt/Ge/Le（真实导出样本 OB124 确认）
                string op = string.IsNullOrWhiteSpace(cmp.Op) ? "Eq" : cmp.Op;
                int u = uid++;
                parts.AppendLine("    <Part Name=\"" + Escape(op) + "\" UId=\"" + u + "\">");
                parts.AppendLine("      <TemplateValue Name=\"SrcType\" Type=\"Type\">" + Escape(cmp.DataType ?? "Int") + "</TemplateValue>");
                parts.AppendLine("    </Part>");
                WireAddress(cmp.In1, u, "in1", ref uid, accesses, wires);
                WireAddress(cmp.In2, u, "in2", ref uid, accesses, wires);
                // 比较指令电源流：pre(使能) → in1/in2 运算 → out
                return new BuiltNode { Uid = u, LeftPin = "pre", RightPin = "out" };
            }
            if (e is LadParallel par)
            {
                int n = par.Branches.Count;
                int ou = uid++; // 预留 O 的 UId（Cardinality = 支路数）
                var fanIn = new List<PinRef>();
                int k = 1;
                foreach (var branch in par.Branches)
                {
                    var bn = BuildSeries(branch, ref uid, accesses, parts, wires, false);
                    if (bn != null)
                    {
                        // 支路末端 -> O 的 in{k}
                        if (!string.IsNullOrEmpty(bn.RightPin))
                            WireSimple(bn.Uid, bn.RightPin, ou, "in" + k, ref uid, wires);
                        // 记录该支路首元件的 in，供左母线/前级扇入
                        if (bn.LeftFanOut != null)
                            fanIn.AddRange(bn.LeftFanOut);
                        else if (!string.IsNullOrEmpty(bn.LeftPin))
                            fanIn.Add(new PinRef { UId = bn.Uid, Pin = bn.LeftPin });
                    }
                    k++;
                }
                // 各支路 parts 已写入，最后写 O 本身（与真实导出一致：O 排在分支之后）
                parts.AppendLine("    <Part Name=\"O\" UId=\"" + ou + "\">");
                parts.AppendLine("      <TemplateValue Name=\"Card\" Type=\"Cardinality\">" + n + "</TemplateValue>");
                parts.AppendLine("    </Part>");
                return new BuiltNode { Uid = ou, LeftPin = null, LeftFanOut = fanIn, RightPin = "out" };
            }
            throw new ArgumentException("未知 LAD 元件类型: " + e.GetType().Name);
        }

        // 仅创建 Access 节点（不连线），返回其 UId，供需要在同一条 Wire 中并入地址的场景使用
        private static int CreateAccess(LadAddress addr, ref int uid, StringBuilder accesses)
        {
            int au = uid++;
            accesses.Append("    <Access Scope=\"" + (addr.Literal ? "LiteralConstant" : (addr.Local ? "LocalVariable" : "GlobalVariable")) + "\" UId=\"" + au + "\"");
            if (addr.Literal)
            {
                accesses.AppendLine("><Constant>");
                accesses.AppendLine("      <ConstantType>" + Escape(addr.LiteralType ?? "Int") + "</ConstantType>");
                accesses.AppendLine("      <ConstantValue>" + Escape(addr.LiteralValue ?? "0") + "</ConstantValue>");
                accesses.AppendLine("    </Constant></Access>");
            }
            else
            {
                accesses.AppendLine("><Symbol>");
                foreach (var comp in addr.Path)
                    accesses.AppendLine("      <Component Name=\"" + Escape(StripQuotes(comp)) + "\" />");
                accesses.AppendLine("    </Symbol></Access>");
            }
            return au;
        }

        // 把地址接到元件的指定引脚：在 accesses 流创建 Access 节点 + 在 wires 流连线(Access -> 引脚)
        // 用于触点/MOVE/指令盒等拥有独立地址引脚的元件（线圈不调用此函数）。
        private static void WireAddress(LadAddress addr, int partUid, string pin, ref int uid,
            StringBuilder accesses, StringBuilder wires)
        {
            if (addr == null)
                return;
            int au = CreateAccess(addr, ref uid, accesses);
            int w = uid++;
            wires.AppendLine("  <Wire UId=\"" + w + "\">");
            wires.AppendLine("    <IdentCon UId=\"" + au + "\" />");
            wires.AppendLine("    <NameCon UId=\"" + partUid + "\" Name=\"" + pin + "\" />");
            wires.AppendLine("  </Wire>");
        }

        // ---- 工具 -------------------------------------------------------------

        private static Dictionary<string, List<LadMember>> DefaultSections(string blockType)
        {
            var d = new Dictionary<string, List<LadMember>>();
            if (blockType == "FB")
                foreach (var s in new[] { "Input", "Output", "InOut", "Static", "Temp", "Constant" })
                    d[s] = new List<LadMember>();
            else if (blockType == "FC")
                foreach (var s in new[] { "Input", "Output", "InOut", "Temp", "Constant" })
                    d[s] = new List<LadMember>();
            else // OB
                foreach (var s in new[] { "Input", "Temp", "Constant" })
                    d[s] = new List<LadMember>();
            return d;
        }

        private static string StripQuotes(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = s.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
                s = s.Substring(1, s.Length - 2);
            return s;
        }

        private static string DocumentInfo()
        {
            return
@"  <DocumentInfo>
    <Created>" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + @"</Created>
    <ExportSetting>None</ExportSetting>
    <InstalledProducts>
      <Product>
        <DisplayName>Totally Integrated Automation Portal</DisplayName>
        <DisplayVersion>" + EngineeringVersion + @"</DisplayVersion>
      </Product>
      <Product>
        <DisplayName>STEP 7 Professional</DisplayName>
        <DisplayVersion>" + EngineeringVersion + @"</DisplayVersion>
      </Product>
    </InstalledProducts>
  </DocumentInfo>";
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;
            // 用 SecurityElement.Escape 静态方法替代每次 new XmlDocument 的实现，
            // 功能等价（转义 <>&'"），但零分配，避免 LAD 块构建中数百次调用的 GC 压力。
            return System.Security.SecurityElement.Escape(value);
        }
    }
}
