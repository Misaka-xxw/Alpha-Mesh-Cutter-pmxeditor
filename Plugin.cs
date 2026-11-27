using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PEPlugin;
using PEPlugin.Pmx;
using SlimDX;

public sealed class AlphaMeshCutter : PEPluginClass
{
    public override string Name { get { return "Alpha Mesh Cutter"; } }
    public override string Version { get { return "1.4.0"; } }
    public override string Description { get { return "Clip PMX geometry using texture alpha."; } }

    public override IPEPluginOption Option { get { return new PEPluginOption(false, true, Name); } }

    public override void Run(IPERunArgs args)
    {
        if (args.IsBootup) return;
        try
        {
            using (var dialog = new CutterDialog(args.Host)) dialog.ShowDialog();
        }
        catch (Exception error) { MessageBox.Show(error.Message, Name); }
    }
}

internal sealed class CutterDialog : Form
{
    private readonly IPEPluginHost host;
    private readonly string original;
    private readonly ComboBox materials = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 390 };
    private readonly ComboBox language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly NumericUpDown threshold = new NumericUpDown { Minimum = 1, Maximum = 255, Value = 128 };
    private readonly NumericUpDown step = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 1 };
    private readonly NumericUpDown smoothing = new NumericUpDown { Minimum = 0, Maximum = 8, DecimalPlaces = 1, Increment = 0.5m, Value = 0.5m, Width = 55 };
    private readonly ComboBox algorithm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly NumericUpDown angle = new NumericUpDown { Minimum = 1, Maximum = 85, Value = 75, Width = 50 };
    private readonly Label algorithmLabel = new Label { AutoSize = true };
    private readonly Label angleLabel = new Label { AutoSize = true };
    private readonly Label smoothingLabel = new Label { AutoSize = true };
    private readonly PictureBox preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 62 };
    private readonly Label thresholdLabel = new Label { AutoSize = true };
    private readonly Label stepLabel = new Label { AutoSize = true };
    private readonly Button previewButton = new Button { AutoSize = true };
    private readonly Button apply = new Button { AutoSize = true };
    private readonly Button undo = new Button { AutoSize = true, Enabled = false };
    private readonly Button save = new Button { AutoSize = true, Enabled = false };
    private int undoCount;
    private string backup;
    private AlphaMask cachedMask;
    private Tuple<string, DateTime, long, decimal, decimal, decimal, decimal> cachedMaskKey;

    public CutterDialog(IPEPluginHost host)
    {
        this.host = host;
        original = host.Connector.Pmx.CurrentPath;
        Text = "Alpha Mesh Cutter";
        ClientSize = new Size(760, 670);
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(590, 540);
        StartPosition = FormStartPosition.CenterScreen;
        BuildLayout();
        language.Items.AddRange(new object[] { "简体中文", "English", "日本語" });
        language.SelectedIndexChanged += (s, e) => Translate();
        language.SelectedIndex = 0;
        var model = host.Connector.Pmx.GetCurrentState();
        for (int i = 0; i < model.Material.Count; i++)
            materials.Items.Add(string.Format("{0:00}  {1}", i, model.Material[i].Name));
        if (materials.Items.Count > 0)
            materials.SelectedIndex = Math.Max(0, Math.Min(materials.Items.Count - 1, host.Connector.Form.SelectedMaterialIndex));
        materials.SelectedIndexChanged += (s, e) => ClearPreview();
        threshold.ValueChanged += (s, e) => ClearPreview();
        step.ValueChanged += (s, e) => ClearPreview();
        smoothing.ValueChanged += (s, e) => ClearPreview();
        angle.ValueChanged += (s, e) => ClearPreview();
        algorithm.SelectedIndexChanged += (s, e) =>
        {
            angle.Enabled = algorithm.SelectedIndex == 1;
            ClearPreview();
        };
        previewButton.Click += (s, e) => Execute(Preview);
        apply.Click += (s, e) => Execute(Apply);
        undo.Click += (s, e) => Execute(UndoCut);
        save.Click += (s, e) => Execute(SaveCopy);
    }

    private void BuildLayout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var selection = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        materials.Dock = DockStyle.Fill;
        selection.Controls.Add(materials, 0, 0);
        selection.Controls.Add(language, 1, 0);
        layout.Controls.Add(selection, 0, 0);

        var settings = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 5, RowCount = 2 };
        for (int i = 0; i < 5; i++) settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        AddSetting(settings, 0, thresholdLabel, threshold);
        AddSetting(settings, 1, stepLabel, step);
        AddSetting(settings, 2, algorithmLabel, algorithm);
        AddSetting(settings, 3, smoothingLabel, smoothing);
        AddSetting(settings, 4, angleLabel, angle);
        layout.Controls.Add(settings, 0, 1);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            Padding = new Padding(0, 4, 0, 4)
        };
        actions.Controls.AddRange(new Control[] { previewButton, apply, undo, save });
        layout.Controls.Add(actions, 0, 2);
        preview.BackColor = Color.FromArgb(45, 47, 52);
        layout.Controls.Add(preview, 0, 3);
        status.Dock = DockStyle.Top;
        status.Margin = new Padding(3, 6, 3, 0);
        layout.Controls.Add(status, 0, 4);
        Controls.Add(layout);
    }

    private static void AddSetting(TableLayoutPanel table, int column, Label label, Control editor)
    {
        label.Anchor = AnchorStyles.Left;
        editor.Dock = DockStyle.Fill;
        table.Controls.Add(label, column, 0);
        table.Controls.Add(editor, column, 1);
    }

    private string L(string zh, string en, string ja)
    {
        return language.SelectedIndex == 1 ? en : language.SelectedIndex == 2 ? ja : zh;
    }

    private void Translate()
    {
        thresholdLabel.Text = L("Alpha 阈值", "Alpha threshold", "αしきい値");
        stepLabel.Text = L("步长 (px)", "Step (px)", "間隔 (px)");
        int selectedAlgorithm = Math.Max(0, algorithm.SelectedIndex);
        algorithm.Items.Clear();
        algorithm.Items.AddRange(new object[] { L("距离平滑", "Distance", "距離"),
            L("角度平滑", "Angle", "角度") });
        algorithm.SelectedIndex = selectedAlgorithm;
        angle.Enabled = selectedAlgorithm == 1;
        algorithmLabel.Text = L("平滑算法", "Method", "平滑化方式");
        angleLabel.Text = L("转角上限 (°)", "Max turn (°)", "最大偏角 (°)");
        smoothingLabel.Text = L("轮廓平滑 (px)", "Smoothing (px)", "平滑化 (px)");
        previewButton.Text = L("预览", "Preview", "プレビュー");
        apply.Text = L("执行裁剪", "Cut mesh", "切り抜く");
        undo.Text = L("撤销", "Undo", "元に戻す");
        save.Text = L("保存副本", "Save copy", "コピーを保存");
    }

    private void ClearPreview()
    {
        var old = preview.Image;
        preview.Image = null;
        if (old != null) old.Dispose();
        status.Text = "";
    }

    private void Execute(Action action)
    {
        UseWaitCursor = true;
        try { action(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Text); }
        finally { UseWaitCursor = false; }
    }

    private string Texture(IPXMaterial material)
    {
        if (string.IsNullOrEmpty(original) || !File.Exists(original))
            throw new InvalidOperationException(L("请先打开磁盘上的 PMX 文件。", "Open an existing PMX file first.", "既存の PMX ファイルを開いてください。"));
        if (material.PrimitiveType != PrimitiveType.Tri || string.IsNullOrWhiteSpace(material.Tex))
            throw new InvalidOperationException(L("请选择带主贴图的三角面材质。", "Select a triangle material with a main texture.", "メインテクスチャのある三角形材質を選択してください。"));
        return Path.Combine(Path.GetDirectoryName(original), material.Tex);
    }

    private IPXMaterial Selected(IPXPmx model)
    {
        if (materials.SelectedIndex < 0)
            throw new InvalidOperationException(L("请选择材质。", "Select a material.", "材質を選択してください。"));
        return model.Material[materials.SelectedIndex];
    }

    private AlphaMask Mask(string path)
    {
        var file = new FileInfo(path);
        decimal maximumTurn = algorithm.SelectedIndex == 1 ? angle.Value : 0;
        var key = Tuple.Create(file.FullName, file.LastWriteTimeUtc, file.Length,
            threshold.Value, step.Value, smoothing.Value, maximumTurn);
        if (!key.Equals(cachedMaskKey))
        {
            cachedMask = new AlphaMask(path, (int)threshold.Value, (int)step.Value,
                (double)smoothing.Value, (double)maximumTurn);
            cachedMaskKey = key;
        }
        return cachedMask;
    }

    private void Preview()
    {
        var material = Selected(host.Connector.Pmx.GetCurrentState());
        string path = Texture(material);
        var mask = Mask(path);
        ClearPreview();
        preview.Image = MeshPreview.Render(path, PreviewTriangles(material, mask));
        status.Text = L("绿色覆盖区为裁剪后保留的网格。", "Green overlay shows retained geometry.", "緑の領域は切り抜き後に残るメッシュです。");
    }

    private static IEnumerable<Vector2[]> PreviewTriangles(IPXMaterial material, AlphaMask mask)
    {
        foreach (var face in material.Faces)
        {
            Vector2 a = face.Vertex1.UV, b = face.Vertex2.UV, c = face.Vertex3.UV;
            foreach (var piece in mask.Clip(new[] { a, b, c }))
            {
                yield return new[] {
                    a * piece[0].X + b * piece[0].Y + c * piece[0].Z,
                    a * piece[1].X + b * piece[1].Y + c * piece[1].Z,
                    a * piece[2].X + b * piece[2].Y + c * piece[2].Z
                };
            }
        }
    }

    private void Apply()
    {
        var model = host.Connector.Pmx.GetCurrentState();
        var material = Selected(model);
        string path = Texture(material);
        if (model.SoftBody.Any(s => s.Material == material))
            throw new InvalidOperationException(L("当前材质关联了软体。", "The selected material belongs to a soft body.", "選択した材質にはソフトボディが設定されています。"));
        var mask = Mask(path);
        if (backup == null)
        {
            string file = Path.Combine(Path.GetDirectoryName(original),
                Path.GetFileNameWithoutExtension(original) + ".alpha-backup-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".pmx");
            File.Copy(original, file, false);
            backup = file;
        }
        int vertices = model.Vertex.Count, faces = material.Faces.Count;
        var originalVertices = MaterialVertices(material);
        new MeshCut(model, host.Builder.Pmx).Apply(material, mask);
        var usedVertices = MaterialVertices(material);
        int keptVertices = usedVertices.Count(originalVertices.Contains);
        int addedVertices = usedVertices.Count - keptVertices;
        host.Connector.Pmx.Update(model);
        undoCount = host.Connector.Form.UndoCount;
        undo.Enabled = true;
        save.Enabled = true;
        RefreshEditor();
        status.Text = string.Format(L("材质面 {0} → {1}，引用顶点 {2} → {3}（保留 {4}，新增 {5}）\n模型顶点 {6} → {7}，备份 {8}",
            "Material faces {0} → {1}, used vertices {2} → {3} ({4} kept, {5} added)\nModel vertices {6} → {7}, backup {8}",
            "材質面 {0} → {1}、参照頂点 {2} → {3}（保持 {4}、追加 {5}）\nモデル頂点 {6} → {7}、バックアップ {8}"),
            faces, material.Faces.Count, originalVertices.Count, usedVertices.Count, keptVertices, addedVertices,
            vertices, model.Vertex.Count, Path.GetFileName(backup));
    }

    private static System.Collections.Generic.HashSet<IPXVertex> MaterialVertices(IPXMaterial material)
    {
        return new System.Collections.Generic.HashSet<IPXVertex>(
            material.Faces.SelectMany(f => new[] { f.Vertex1, f.Vertex2, f.Vertex3 }));
    }

    private void RefreshEditor()
    {
        host.Connector.Form.UpdateList(PEPlugin.Pmd.UpdateObject.All);
        host.Connector.View.PmxView.UpdateModel();
        host.Connector.View.PmxView.UpdateView();
    }

    private void UndoCut()
    {
        if (undoCount <= 0 || host.Connector.Form.UndoCount != undoCount)
            throw new InvalidOperationException(L("编辑器的撤销记录已变化，请使用编辑器撤销。", "The editor undo history has changed. Use the editor's Undo command.", "履歴が変わりました。エディターの「元に戻す」を使用してください。"));
        host.Connector.Form.Undo();
        undo.Enabled = false;
        RefreshEditor();
        ClearPreview();
    }

    private void SaveCopy()
    {
        var folder = Path.GetDirectoryName(original);
        using (var dialog = new SaveFileDialog { Filter = "PMX (*.pmx)|*.pmx", InitialDirectory = folder,
            FileName = Path.GetFileNameWithoutExtension(original) + ".alpha-cut.pmx", OverwritePrompt = false })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (!string.Equals(folder, Path.GetDirectoryName(dialog.FileName), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L("请在原模型目录保存，以保留相对贴图路径。", "Save in the source directory to keep relative texture paths.", "相対テクスチャパスを維持するため元のフォルダーに保存してください。"));
            var model = host.Connector.Pmx.GetCurrentState();
            var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pmx");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew)) model.ToStream(stream);
                File.Move(temp, dialog.FileName);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            status.Text = dialog.FileName;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearPreview();
        base.Dispose(disposing);
    }
}
