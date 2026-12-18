/****************************************************************************
 * Description: 
 * 
 * Document: https://github.com/hiramtan/HiProtobuf
 * Author: hiramtan@live.com
 ****************************************************************************/

using Google.Protobuf;
using Google.Protobuf.Collections;
using HiFramework.Assert;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Reflection;
using OfficeOpenXml;
using HiFramework.Log;
using System.Collections.Generic;
using System.Threading;

namespace HiProtobuf.Lib
{
    internal class DataHandler
    {
        public const string NameSpace = "Depth.Tmp";
        private Assembly _assembly;
        private object _excelIns;
        private readonly LocalizationRegistry _localizationRegistry = new LocalizationRegistry();
        private readonly EnumRegistry _enumRegistry;

        private sealed class DataSource
        {
            public string ExcelPath { get; set; }
            public string NameSpace { get; set; }
            public string ClassName { get; set; }
        }

        public DataHandler(EnumRegistry enumRegistry = null)
        {
            _enumRegistry = enumRegistry;
            ResetDataDirectory(Settings.Export_Folder + Settings.dat_folder);

            var locFolder = Settings.Export_Folder + Settings.localization_folder;
            // Don't delete localization folder to preserve existing localization.json
            Directory.CreateDirectory(locFolder);
        }

        internal static void ResetDataDirectory(string path) {
            const int maxAttempts = 5;
            const int delayMilliseconds = 200;
            string folder = Path.GetFullPath(path);
            for (int attempt = 1; ; attempt++) {
                try {
                    DirectoryInfo directory = new DirectoryInfo(folder);
                    if (directory.Exists) {
                        ClearReadOnlyDataFiles(directory);
                        directory.Delete(true);
                    }
                    Directory.CreateDirectory(folder);
                    return;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) {
                    string detail = $"清理数据目录失败，目录 {folder}，HRESULT 0x{ex.HResult:X8}，{ex.Message}";
                    // Windows 可能在其他进程短暂访问文件时返回拒绝访问、共享冲突或锁冲突。
                    bool retryable = ex is UnauthorizedAccessException ||
                        ex.HResult == unchecked((int)0x80070020) || ex.HResult == unchecked((int)0x80070021);
                    if (!retryable || attempt >= maxAttempts) {
                        Log.Error($"{detail} 请检查删除权限及文件占用情况。");
                        throw;
                    }
                    Log.Warning($"{detail} {delayMilliseconds} 毫秒后重试（{attempt}/{maxAttempts - 1}）。");
                    Thread.Sleep(delayMilliseconds);
                }
            }
        }

        private static void ClearReadOnlyDataFiles(DirectoryInfo directory) {
            // 只修改本工具生成的数据文件，不跟随目录联接或符号链接。
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) {
                return;
            }
            foreach (FileInfo file in directory.GetFiles("Excel_*.dat")) {
                if (file.IsReadOnly && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    string.Equals(file.Extension, ".dat", StringComparison.OrdinalIgnoreCase)) {
                    Log.Warning($"清除旧数据文件的只读属性：{file.FullName}");
                    file.IsReadOnly = false;
                }
            }
        }

        public void Process()
        {
            var dllPath = Settings.Export_Folder + Settings.language_folder + Settings.csharp_dll_folder + Compiler.DllName;
            // Load into memory to avoid locking the DLL file, so the folder can be deleted next run
            var dllBytes = File.ReadAllBytes(dllPath);
            _assembly = Assembly.Load(dllBytes);
            
            // Load existing localization data before processing
            LoadLocalization();

            var protoFolder = Settings.Export_Folder + Settings.proto_folder;
            var dataSources = GetDataSources(protoFolder);
            PrepareLocalization(dataSources);

            foreach (var dataSource in dataSources)
            {
                ProcessData(dataSource.ExcelPath, dataSource.NameSpace, dataSource.ClassName);
            }
            ExportLocalization();
        }

        private List<DataSource> GetDataSources(string protoFolder)
        {
            var dataSources = new List<DataSource>();
            string[] files = Directory.GetFiles(protoFolder, "*.proto", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string protoPath = files[i];
                string strClassName = Path.GetFileNameWithoutExtension(protoPath);
                if (strClassName == "Common" || strClassName == "Vector")
                {
                    continue;
                }
                string strNameSpace = "";
                if (ProtoHandler.ClassNamespaceMap.TryGetValue(strClassName, out var ns))
                {
                    strNameSpace = ns;
                }
                else
                {
                    Log.Info($"Class {strClassName} not found in ProtoHandler.ClassNamespaceMap, using empty namespace.");
                }
                string excelPath = Settings.Excel_Folder + "/" + strNameSpace + ".xlsx";
                dataSources.Add(new DataSource
                {
                    ExcelPath = excelPath,
                    NameSpace = strNameSpace,
                    ClassName = strClassName
                });
            }
            return dataSources;
        }

        private void PrepareLocalization(IEnumerable<DataSource> dataSources)
        {
            var currentValues = CollectLocalizationValues(dataSources);
            var result = _localizationRegistry.Reconcile(currentValues);

            foreach (var change in result.Changes)
            {
                if (string.IsNullOrEmpty(change.NewValue))
                {
                    Log.Info($"本地化文本已无引用，ID {change.Key} 已置空。原文本：{change.OldValue}");
                }
                else
                {
                    Log.Info($"复用本地化 ID {change.Key}：{change.OldValue} -> {change.NewValue}");
                }
            }

            Log.Info($"本地化整理完成：复用 {result.ReusedCount} 个 ID，新增 {result.AllocatedCount} 个 ID，保留 {result.EmptyCount} 个空闲 ID。");
        }

        private List<string> CollectLocalizationValues(IEnumerable<DataSource> dataSources)
        {
            var values = new List<string>();
            foreach (var dataSource in dataSources)
            {
                AssertThat.IsTrue(File.Exists(dataSource.ExcelPath), "Excel file can not find");
                var fileInfo = new FileInfo(dataSource.ExcelPath);
                using (var excelPackage = new ExcelPackage(fileInfo))
                {
                    foreach (var worksheet in excelPackage.Workbook.Worksheets)
                    {
                        if (!dataSource.ClassName.Equals(worksheet.Name) ||
                            worksheet.Tables == null ||
                            worksheet.Tables.Count == 0)
                        {
                            continue;
                        }

                        var table = worksheet.Tables[0];
                        var startRow = table.Address.Start.Row;
                        var endRow = table.Address.End.Row;
                        var startCol = table.Address.Start.Column;
                        var endCol = table.Address.End.Column;
                        for (int row = startRow + 3; row <= endRow; row++)
                        {
                            for (int column = startCol; column <= endCol; column++)
                            {
                                var variableType = worksheet.Cells[startRow + 1, column].Value?.ToString();
                                var variableValue = worksheet.Cells[row, column].Value?.ToString();
                                AddLocalizationValues(values, variableType, variableValue);
                            }
                        }
                    }
                }
            }
            return values;
        }

        private static void AddLocalizationValues(ICollection<string> values, string type, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            if (type == Common.text_)
            {
                values.Add(value);
                return;
            }

            if (type == Common.text_s)
            {
                foreach (var text in SplitTextValues(value))
                {
                    if (!string.IsNullOrEmpty(text))
                    {
                        values.Add(text);
                    }
                }
            }
        }

        private static IEnumerable<string> SplitTextValues(string value)
        {
            return value.Trim('"').Split('|');
        }

        // ... existing code ...
        private void ProcessData(string path, string strNameSpace, string strClassName)
        {
            AssertThat.IsTrue(File.Exists(path), "Excel file can not find");
            var name = Path.GetFileNameWithoutExtension(path);
            var fileInfo = new FileInfo(path);
            using (ExcelPackage excelPackage = new ExcelPackage(fileInfo))
            {
                foreach (ExcelWorksheet _worksheet in excelPackage.Workbook.Worksheets)
                {
                    if (strClassName.Equals(_worksheet.Name) == false)
                    {
                        continue;
                    }
                    if (_worksheet.Tables == null || _worksheet.Tables.Count == 0)
                    {
                        Log.Warning($"Worksheet {_worksheet.Name} 没有找到Table");
                        continue;
                    }
                    var _table = _worksheet.Tables[0];
                    var startRow = _table.Address.Start.Row;
                    var endRow = _table.Address.End.Row;
                    var startCol = _table.Address.Start.Column;
                    var endCol = _table.Address.End.Column;

                    string excelInsName = $"{strNameSpace}.Excel_" + _worksheet.Name;
                    _excelIns = _assembly.CreateInstance(excelInsName);
                    if (_excelIns == null)
                    {
                        string errorInfo = $"文件不存在空间: {strNameSpace}, 类名: {_worksheet.Name}, Excel文件: {name}.xlsx";
                        Log.Error(errorInfo);
                        continue;
                    }

                    var excel_Type = _excelIns.GetType();
                    var dataProp = excel_Type.GetProperty("Data");
                    var dataIns = dataProp.GetValue(_excelIns);
                    var dataType = dataProp.PropertyType;
                    var insTypeName = $"{strNameSpace}.{_worksheet.Name}";

                    // 数据从table的第4行开始
                    for (int i = startRow + 3; i <= endRow; i++)
                    {
                        var ins = _assembly.CreateInstance(insTypeName);
                        if (ins == null)
                        {
                            string errorInfo = $"Excel文件: {name}.xlsx，命名空间: [{strNameSpace}], 类名: [{_worksheet.Name}] 无法在被注册列表找到";
                            Log.Error(errorInfo);
                            break;
                        }
                        var addMethod = dataType.GetMethod("Add", new Type[] { ins.GetType() });
                        addMethod.Invoke(dataIns, new[] { ins });
                        for (int j = startCol; j <= endCol; j++)
                        {
                            var variableType = _worksheet.Cells[startRow + 1, j].Value?.ToString();
                            var variableName = _worksheet.Cells[startRow + 2, j].Value?.ToString();
                            var variableValue = _worksheet.Cells[i, j].Value?.ToString();
                            var insType = ins.GetType();
                            FieldInfo insField = FindFieldInfo(insType, variableName);
                            var value = GetVariableValue(variableType, variableValue);
                            if (insField == null)
                            {
                                Log.Info($"文件： {name} 属性： {variableName} 没有反射获取到对应的数据，请检查命名规范");
                            }
                            else
                            {
                                if (variableType == Common.text_)
                                {
                                    var depthTextType = _assembly.GetType("Depth.Localize.DepthText");
                                    if (depthTextType == null)
                                    {
                                        foreach (var t in _assembly.GetTypes())
                                        {
                                            if (t.Name == "DepthText")
                                            {
                                                depthTextType = t;
                                                Log.Info($"Found type: {t.FullName}");
                                                break;
                                            }
                                        }
                                    }
                                    var depthText = Activator.CreateInstance(depthTextType);
                                    var idProp = depthTextType.GetProperty("Id");
                                    idProp.SetValue(depthText, value);
                                    insField.SetValue(ins, depthText);
                                }
                                else if (variableType == Common.vector2_ || variableType == Common.vector3_)
                                {
                                    insField.SetValue(ins, value);
                                }
                                else
                                {
                                    insField.SetValue(ins, value);
                                }
                            }
                        }
                    }
                    Serialize(_excelIns);
                }
            }
        }

        private string GetTextKey(string value)
        {
            return _localizationRegistry.GetKey(value);
        }

        private void ExportLocalization()
        {
            if (_localizationRegistry.Count == 0)
            {
                return;
            }
            var path = Settings.Export_Folder + Settings.localization_folder + "/localization.json";
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("{");
            int count = 0;
            foreach (var kvp in _localizationRegistry.Entries)
            {
                count++;
                var key = EscapeJsonString(kvp.Key);
                var value = EscapeJsonString(kvp.Value);
                sb.AppendLine($"  \"{key}\": \"{value}\"{(count < _localizationRegistry.Count ? "," : "")}");
            }
            sb.AppendLine("}");
            WriteAllTextWithRetry(path, sb.ToString());
            Log.Info($"Localization file generated: {path}");
        }

        private void WriteAllTextWithRetry(string path, string contents)
        {
            const int maxRetryCount = 5;
            const int retryDelayMilliseconds = 200;

            for (int i = 0; i < maxRetryCount; i++)
            {
                try
                {
                    File.WriteAllText(path, contents);
                    return;
                }
                catch (IOException ex)
                {
                    if (i == maxRetryCount - 1)
                    {
                        Log.Error($"Failed to write localization file: {path}. {ex.Message}");
                        throw;
                    }
                    Thread.Sleep(retryDelayMilliseconds);
                }
            }
        }

        private string EscapeJsonString(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            return input.Replace("\\", "\\\\")
                        .Replace("\"", "\\\"")
                        .Replace("\n", "\\n")
                        .Replace("\r", "\\r")
                        .Replace("\t", "\\t");
        }

        private string UnescapeJsonString(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < input.Length; i++)
            {
                if (input[i] == '\\' && i + 1 < input.Length)
                {
                    switch (input[i + 1])
                    {
                        case 'n': sb.Append('\n'); i++; break;
                        case 'r': sb.Append('\r'); i++; break;
                        case 't': sb.Append('\t'); i++; break;
                        case '\\': sb.Append('\\'); i++; break;
                        case '"': sb.Append('"'); i++; break;
                        default: sb.Append(input[i]); break;
                    }
                }
                else
                {
                    sb.Append(input[i]);
                }
            }
            return sb.ToString();
        }

        private void LoadLocalization()
        {
            var path = Settings.Export_Folder + Settings.localization_folder + "/localization.json";
            if (!File.Exists(path))
            {
                Log.Info("No existing localization.json found, starting fresh.");
                return;
            }

            try
            {
                var content = File.ReadAllText(path);
                var pattern = @"""([^""\\]*(?:\\.[^""\\]*)*)""\s*:\s*""([^""\\]*(?:\\.[^""\\]*)*)""";
                var matches = Regex.Matches(content, pattern);
                foreach (Match match in matches)
                {
                    var key = UnescapeJsonString(match.Groups[1].Value);
                    var value = UnescapeJsonString(match.Groups[2].Value);
                    _localizationRegistry.Load(key, value);
                }
                Log.Info($"Loaded {matches.Count} localization entries from {path}.");
            }
            catch (Exception ex)
            {
                Log.Error($"Failed to load localization.json: {ex.Message}");
            }
        }

        // ... existing code ...

        object GetVariableValue(string type, string value)
        {
            string enumType;
            bool isArray;
            if (EnumRegistry.TryGetEnumType(type, out enumType, out isArray))
            {
                AssertThat.IsNotNull(_enumRegistry, "Enum registry is missing");
                if (!isArray)
                {
                    return _enumRegistry.Resolve(enumType, value);
                }
                RepeatedField<uint> values = new RepeatedField<uint>();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    foreach (string item in value.Trim('"').Split('|'))
                    {
                        values.Add(_enumRegistry.Resolve(enumType, item));
                    }
                }
                return values;
            }
            var isEmpty = false;
            if (string.IsNullOrEmpty(value))
            {
                isEmpty = true;
            }
            if (type == Common.double_)
                return isEmpty ? 0 : double.Parse(value);
            if (type == Common.float_)
                return isEmpty ? 0 : float.Parse(value);
            if (type == Common.int32_)
                return isEmpty ? 0 : int.Parse(value);
            if (type == Common.int64_)
                return isEmpty ? 0 : long.Parse(value);
            if (type == Common.uint32_)
                return isEmpty ? 0 : uint.Parse(value);
            if (type == Common.uint64_)
                return isEmpty ? 0 : ulong.Parse(value);
            if (type == Common.sint32_)
                return isEmpty ? 0 : int.Parse(value);
            if (type == Common.sint64_)
                return isEmpty ? 0 : long.Parse(value);
            if (type == Common.fixed32_)
                return isEmpty ? 0 : uint.Parse(value);
            if (type == Common.fixed64_)
                return isEmpty ? 0 : ulong.Parse(value);
            if (type == Common.sfixed32_)
                return isEmpty ? 0 : int.Parse(value);
            if (type == Common.sfixed64_)
                return isEmpty ? 0 : long.Parse(value);
            if (type == Common.bool_)
                return isEmpty ? false : (value == "1");
            if (type == Common.string_)
                return isEmpty ? string.Empty : value.ToString();
            if (type == Common.bytes_)
                return isEmpty ? ByteString.CopyFromUtf8(string.Empty) : ByteString.CopyFromUtf8(value.ToString());
            if (type == Common.text_)
                return isEmpty ? 0 : uint.Parse(GetTextKey(value));
            if (type == Common.vector2_)
            {
                var vector2Type = _assembly.GetType("Depth.Core.Vector2");
                if (vector2Type == null)
                {
                    foreach (var t in _assembly.GetTypes())
                    {
                        if (t.Name == "Vector2")
                        {
                            vector2Type = t;
                            break;
                        }
                    }
                }
                if (vector2Type == null)
                {
                    Log.Error($"Cannot find Vector2 type in assembly");
                    return null;
                }
                var vector2 = Activator.CreateInstance(vector2Type);
                if (!isEmpty)
                {
                    var parts = value.Split(';');
                    if (parts.Length >= 1)
                    {
                        var xProp = vector2Type.GetProperty("X");
                        xProp.SetValue(vector2, float.Parse(parts[0]));
                    }
                    if (parts.Length >= 2)
                    {
                        var yProp = vector2Type.GetProperty("Y");
                        yProp.SetValue(vector2, float.Parse(parts[1]));
                    }
                }
                return vector2;
            }
            if (type == Common.vector3_)
            {
                var vector3Type = _assembly.GetType("Depth.Core.Vector3");
                if (vector3Type == null)
                {
                    foreach (var t in _assembly.GetTypes())
                    {
                        if (t.Name == "Vector3")
                        {
                            vector3Type = t;
                            break;
                        }
                    }
                }
                if (vector3Type == null)
                {
                    Log.Error($"Cannot find Vector3 type in assembly");
                    return null;
                }
                var vector3 = Activator.CreateInstance(vector3Type);
                if (!isEmpty)
                {
                    var parts = value.Split(';');
                    if (parts.Length >= 1)
                    {
                        var xProp = vector3Type.GetProperty("X");
                        xProp.SetValue(vector3, float.Parse(parts[0]));
                    }
                    if (parts.Length >= 2)
                    {
                        var yProp = vector3Type.GetProperty("Y");
                        yProp.SetValue(vector3, float.Parse(parts[1]));
                    }
                    if (parts.Length >= 3)
                    {
                        var zProp = vector3Type.GetProperty("Z");
                        zProp.SetValue(vector3, float.Parse(parts[2]));
                    }
                }
                return vector3;
            }
            if (type == Common.double_s)
            {
                RepeatedField<double> newValue = new RepeatedField<double>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(double.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.float_s)
            {
                RepeatedField<float> newValue = new RepeatedField<float>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(float.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.int32_s)
            {
                RepeatedField<int> newValue = new RepeatedField<int>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(int.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.int64_s)
            {
                RepeatedField<long> newValue = new RepeatedField<long>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(long.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.uint32_s)
            {
                RepeatedField<uint> newValue = new RepeatedField<uint>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(uint.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.uint64_s)
            {
                RepeatedField<ulong> newValue = new RepeatedField<ulong>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(ulong.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.sint32_s)
            {
                RepeatedField<int> newValue = new RepeatedField<int>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(int.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.sint64_s)
            {
                RepeatedField<long> newValue = new RepeatedField<long>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(long.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.fixed32_s)
            {
                RepeatedField<uint> newValue = new RepeatedField<uint>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(uint.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.fixed64_s)
            {
                RepeatedField<ulong> newValue = new RepeatedField<ulong>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(ulong.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.sfixed32_s)
            {
                RepeatedField<int> newValue = new RepeatedField<int>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(int.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.sfixed64_s)
            {
                RepeatedField<long> newValue = new RepeatedField<long>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(long.Parse(datas[i]));
                    }
                }
                return newValue;
            }
            if (type == Common.bool_s)
            {
                RepeatedField<bool> newValue = new RepeatedField<bool>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(datas[i] == "1");
                    }
                }
                return newValue;
            }
            if (type == Common.string_s)
            {
                RepeatedField<string> newValue = new RepeatedField<string>();
                if (!isEmpty)
                {
                    string data = value.Trim('"');
                    string[] datas = data.Split('|');
                    for (int i = 0; i < datas.Length; i++)
                    {
                        newValue.Add(datas[i]);
                    }
                }
                return newValue;
            }
            if (type == Common.text_s)
            {
                RepeatedField<uint> newValue = new RepeatedField<uint>();
                if (!isEmpty)
                {
                    foreach (var text in SplitTextValues(value))
                    {
                        newValue.Add(uint.Parse(GetTextKey(text)));
                    }
                }
                return newValue;
            }
            Log.Error($"type: {type}  value: {value}");
            return null;
        }

        void Serialize(object obj)
        {
            var type = obj.GetType();
            var path = Settings.Export_Folder + Settings.dat_folder + "/" + type.Name + ".dat";
            using (var output = File.Create(path))
            {
                MessageExtensions.WriteTo((IMessage)obj, output);
            }
        }

        public string FirstCharToLower(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;
            string str = input.First().ToString().ToLower() + input.Substring(1);
            return str;
        }

        private FieldInfo FindFieldInfo(Type insType, string variableName)
        {
            // 1. 原始：首字母小写+下划线
            string fieldName = FirstCharToLower(variableName + "_");
            FieldInfo field = insType.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) return field;

            // 2. 下划线转驼峰（如 enemy_id -> enemyId_）
            string camelCase = ToCamelCase(variableName) + "_";
            field = insType.GetField(camelCase, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) return field;

            // 3. 去掉末尾下划线
            string noEndUnderscore = camelCase.TrimEnd('_');
            field = insType.GetField(noEndUnderscore, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) return field;

            // 4. 全部小写
            string lower = variableName.ToLower() + "_";
            field = insType.GetField(lower, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) return field;

            // 5. 直接用原名
            field = insType.GetField(variableName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) return field;

            return null;
        }

        private string ToCamelCase(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var parts = input.Split('_');
            for (int i = 1; i < parts.Length; i++)
            {
                if (parts[i].Length > 0)
                    parts[i] = char.ToUpper(parts[i][0]) + parts[i].Substring(1);
            }
            return string.Join("", parts);
        }
    }
}
