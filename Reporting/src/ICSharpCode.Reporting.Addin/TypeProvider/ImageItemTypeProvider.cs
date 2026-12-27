using System;
using System.Collections.Generic;
using System.ComponentModel;

using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Globals;
using ICSharpCode.Reporting.Addin.TypeProvider;

namespace ICSharpCode.Reports.Addin.TypeProviders
{
	class ImageItemTypeProvider : TypeDescriptionProvider
	{
		public ImageItemTypeProvider() :  base(TypeDescriptor.GetProvider(typeof(AbstractItem)))
		{
		}
		

		public override ICustomTypeDescriptor GetTypeDescriptor(Type objectType, object instance)
		{
			ICustomTypeDescriptor td = base.GetTypeDescriptor(objectType,instance);
			return new ImageItemTypeDescriptor(td, instance);
		}
	}
	
	
	class ImageItemTypeDescriptor : CustomTypeDescriptor{
		
		public ImageItemTypeDescriptor(ICustomTypeDescriptor parent, object instance)
			: base(parent)
		{
//			instance = instance as BaseTextItem;
		}

		
		public override PropertyDescriptorCollection GetProperties(){
			return GetProperties(null);
		}

		
		public override PropertyDescriptorCollection GetProperties(Attribute[] attributes){
		
			PropertyDescriptorCollection props = base.GetProperties(attributes);
			List<PropertyDescriptor> allProperties = new List<PropertyDescriptor>();
			
			TypeProviderHelper.AddDefaultProperties(allProperties,props);
				
//			PropertyDescriptor prop = prop = props.Find("imageFileName",true);
//			allProperties.Add(prop);
			
			PropertyDescriptor prop = prop = props.Find("Image",true);
			prop = props.Find("Image",true);
			allProperties.Add(prop);
			
			prop = props.Find("ScaleImageToSize",true);
			allProperties.Add(prop);
			
//			prop = props.Find("ImageSource",true);
//			allProperties.Add(prop);
			
//			prop = props.Find("ReportFileName",true);
//			allProperties.Add(prop);
			
//			prop = props.Find("RelativeFileName",true);
//			allProperties.Add(prop);
			
//			prop = props.Find("AbsoluteFileName",true);
//			allProperties.Add(prop);
			
//			prop = props.Find("ColumnName",true);
//			allProperties.Add(prop);
//			
//			prop = props.Find("BaseTableName",true);
//			allProperties.Add(prop);
			
			// The designer adds the name, as it does for the other items.
			
//			prop = props.Find("DataType",true);
//			allProperties.Add(prop);
			
			// Only kept for the file, see BaseImageItem.
			foreach (string name in new[] { "ImageFileName", "RelativeFileName", "ImageSource", "ColumnName", "BaseTableName", "DataType" })
				allProperties.Add(props.Find(name,true));

			return new PropertyDescriptorCollection(allProperties.ToArray());
		}
	}
}
