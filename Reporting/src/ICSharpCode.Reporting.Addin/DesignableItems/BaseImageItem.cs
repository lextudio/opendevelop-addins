/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 21.06.2015
 * Time: 10:35
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */

using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Xml.Serialization;

using ICSharpCode.Reporting.Addin.Dialogs;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reports.Addin.TypeProviders;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
namespace ICSharpCode.Reporting.Addin.DesignableItems
{
	[Designer(typeof(ICSharpCode.Reporting.Addin.Designer.ImageDesigner))]
	public class BaseImageItem:AbstractItem
	{
		string imageFileName;
		// The relative path of the file, and the file name it belongs to: Undo of another picture brings back the path of the old one.
		string relativeFileName, relativeOf;
		Image image;
//		GlobalEnums.ImageSource imageSource;
		(string FileName, DateTime Written) loaded;
		Image picture;
		
		public BaseImageItem(){
			TypeDescriptor.AddProvider(new ImageItemTypeProvider(), typeof(BaseImageItem));
			Size = new Size(300,40);
			BackColor = Color.LightGray;
		}
		
		
		[EditorBrowsableAttribute()]
		protected override void OnPaint(System.Windows.Forms.PaintEventArgs e){
			e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
			base.OnPaint(e);
			Draw(e.Graphics);
		}
		
		
		public override void Draw(Graphics graphics){
		
			if (graphics == null) {
				throw new ArgumentNullException("graphics");
			}
			var rect = new Rectangle(ClientRectangle.Left,ClientRectangle.Top,
			                               ClientRectangle.Right -1,
			                               ClientRectangle.Bottom -1);

			DrawControl(graphics,rect);
			if (ScaleImageToSize) {
				graphics.DrawImage(Image, new Rectangle(Point.Empty, Image.Size));
			} else {
				graphics.DrawImage(Image, ClientRectangle);
			}
		}
		
		
		
		#region Property's
		
		[Category("Image")]
		[EditorAttribute(typeof(PictureFileEditor), typeof(ITypeEditor))]
		public string ImageFileName {
			get { return imageFileName; }
			set { imageFileName = value;
				// Without a report the item is just being read, and the file has both paths, in any order.
				if (ReportSettings == null)
					relativeOf = value;
				Invalidate();
			}
		}
		
		
		static Bitmap FakeImage(Size size, string text){
		
			var b = new Bitmap (size.Width,size.Height);
			using (Graphics g = Graphics.FromImage (b)){
				g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
				g.DrawRectangle (new Pen(Color.Black, 1),
				                 1,1,size.Width -2,size.Height -2);
				
				g.DrawString(text,new Font("Microsoft Sans Serif",
				                           16,
				                           FontStyle.Regular,
				                           GraphicsUnit.Point),
				             new SolidBrush(Color.Gray),
				             new RectangleF(2,2,size.Width,size.Height) );
			}
			return b;
		}
		
		
		/// <summary>The picture of the file, read again only when the file was changed. Null if there is none.</summary>
		Image LoadImage (){
			var fileName = AbsoluteFileName;
			var file = (fileName, System.IO.File.Exists(fileName) ? System.IO.File.GetLastWriteTimeUtc(fileName) : default);
			if (loaded != file) {
				picture?.Dispose();
				picture = PictureFile.Load(fileName);
				loaded = file;
			}
			return picture;
		}
		
		
		// Drawn on every access. In the undo engine's record of the item, a bitmap would need the BinaryFormatter that .NET removed.
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		[XmlIgnoreAttribute]
		public Image Image {
			get {
				string text = "<Dummy Design Image>";
//				if (this.imageSource == GlobalEnums.ImageSource.Database ) {
//					text = "<Database>";
//				}
				
				if (!String.IsNullOrEmpty(imageFileName)) {
					if (LoadImage() is { } loadedPicture)
						return loadedPicture;
					text = PictureFile.NotFound(AbsoluteFileName);
				}
				this.image = FakeImage(Size, text);
				return this.image;
			}
			
			set {
				this.image = value;
//				this.imageSource = GlobalEnums.ImageSource.External;
			}
		}
		
		
		[Category("Layout")]
		public bool ScaleImageToSize {get;set;}
		
		
		
//		[Category("Image")]
//		public GlobalEnums.ImageSource ImageSource {
//			get { return imageSource; }
//			set { imageSource = value; }
//		}
		
			
//		[Category("DataBinding")]
//		public string ColumnName {get;set;}
//		
//		
//		[Category("DataBinding")]
//		public string BaseTableName {get;set;}
//		
//		
//		[Category("DataBinding")]
//		public string DataType {get;set;}
		
		ReportSettings ReportSettings {
			get { return Site?.Container?.Components.OfType<ReportSettings>().FirstOrDefault(); }
		}
		
		
		[Browsable(false)]
		public string RelativeFileName {
			get { return relativeOf == imageFileName ? relativeFileName : PictureFile.RelativeTo(ReportSettings?.FileName, imageFileName); }
			set { relativeFileName = value;
				relativeOf = imageFileName;
			}
		}
		
		
		[XmlIgnoreAttribute]
		[Browsable(false)]
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public string AbsoluteFileName {
			get { return PictureFile.AbsoluteFileName(ReportSettings?.FileName, RelativeFileName, ImageFileName); }
		}
//		public new string Name {get;set;}
		
		#endregion
	}	
}

