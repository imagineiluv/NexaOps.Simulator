using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop
{
    /// <summary>Native WPF isometric mock line. Model dimensions are illustrative; no imported CAD or physical simulation.</summary>
    internal sealed class RealityLineScene : Grid
    {
        private readonly Viewport3D viewport = new();
        private readonly Canvas labels = new(){IsHitTestVisible=false,ClipToBounds=true};
        private readonly Dictionary<string,Border> labelBoxes = new(StringComparer.Ordinal);
        private readonly Dictionary<string,TextBlock> labelText = new(StringComparer.Ordinal);
        private readonly Dictionary<string,Point3D> labelAnchors = new(StringComparer.Ordinal)
        {
            ["pc-mock"]=new Point3D(-6.55,2.78,-2.9),
            ["robot-mock"]=new Point3D(-5.45,2.85,2.2),
            ["conveyor-mock"]=new Point3D(.25,.7,1.65),
            ["sensor-mock"]=new Point3D(-2.1,1.65,.85),
            ["printer"]=new Point3D(.3,2.42,-2.45),
            ["reader"]=new Point3D(3.23,2.95,.18),
            ["plc-mock"]=new Point3D(6.2,2.75,-2.75)
        };
        private string? selectedDevice;
        private readonly OrthographicCamera camera = new();
        private readonly Model3DGroup world = new();
        private readonly Model3DGroup product = new();
        private readonly TranslateTransform3D productPosition = new();
        private readonly Dictionary<GeometryModel3D, string> hitMap = new();
        private readonly Dictionary<(Model3DGroup Parent,string? Device,Color Color),MeshGeometry3D> staticMeshes=new();
        private readonly Dictionary<Color,Material> materialCache=new();
        private readonly List<GeometryModel3D> staticModels=new();
        private readonly Dictionary<string, SolidColorBrush> lamps = new(StringComparer.Ordinal);
        private readonly SolidColorBrush productBrush = new(Color.FromRgb(176, 137, 86));
        private readonly SolidColorBrush productStatusBrush = new(Neutral);
        private readonly RotateTransform3D robotJoint = new(new AxisAngleRotation3D(new Vector3D(0,1,0),0), -5.4, 1.35, 2.15);
        private double viewZoom=1;
        private string? currentJob;
        private double productX = -5.4, productZ;
        internal event Action<string>? DeviceSelected;
        private bool motionEnabled=(RenderCapability.Tier>>16)>=2;
        private double robotAngle;
        internal bool MotionEnabled
        {
            get=>motionEnabled;
            set{motionEnabled=value;if(!value){SetPosition(productX,productZ,false);if(robotJoint.Rotation is AxisAngleRotation3D axis){axis.BeginAnimation(AxisAngleRotation3D.AngleProperty,null);axis.Angle=robotAngle;}}}
        }

        private static readonly Color Steel = Color.FromRgb(158, 174, 184);
        private static readonly Color Dark = Color.FromRgb(44, 58, 69);
        private static readonly Color Black = Color.FromRgb(24, 34, 43);
        private static readonly Color Ivory = Color.FromRgb(218, 222, 222);
        private static readonly Color Orange = Color.FromRgb(224, 141, 52);
        private static readonly Color Blue = Color.FromRgb(56, 109, 153);
        private static readonly Color Neutral = Color.FromRgb(99, 120, 133);
        private static readonly Color Green = Color.FromRgb(54, 194, 136);
        private static readonly Color Red = Color.FromRgb(236, 91, 86);

        internal RealityLineScene()
        {
            Background = new LinearGradientBrush(Color.FromRgb(17,28,40),Color.FromRgb(35,53,66),90);
            ClipToBounds = true;
            camera.Position=new Point3D(9,13,19);
            camera.LookDirection=new Vector3D(-9,-12,-19);
            camera.UpDirection=new Vector3D(0,1,0);
            camera.Width=18.6;
            viewport.Camera=camera;
            viewport.SizeChanged+=(_,_)=>FitView();
            Children.Add(viewport);Children.Add(labels);
            viewport.Children.Add(new ModelVisual3D { Content=world });
            world.Children.Add(new AmbientLight(Color.FromRgb(100,112,126)));
            world.Children.Add(new DirectionalLight(Color.FromRgb(235,244,255),new Vector3D(-3,-6,-4)));
            world.Children.Add(new DirectionalLight(Color.FromRgb(145,165,187),new Vector3D(5,-3,2)));
            DrawFloor();
            DrawConveyor();
            DrawRobot();
            DrawPrinter();
            DrawReader();
            DrawSensor();
            DrawCabinets();
            BuildProduct();foreach(var mesh in staticMeshes.Values)mesh.Freeze();foreach(var model in staticModels)model.Freeze();BuildLabels();
            MouseLeftButtonDown += HitDevice;
            MouseWheel += (_,e)=>{ Zoom(e.Delta>0?0.90:1.11); e.Handled=true; };
        }

        internal void Zoom(double ratio) { viewZoom=Math.Max(.55,Math.Min(1.6,viewZoom*ratio));FitView(); }
        internal void ResetView() { viewZoom=1;FitView(); }
        private void FitView()
        {
            camera.Width=Math.Max(18.6,8.9*(viewport.ActualWidth/Math.Max(1,viewport.ActualHeight)))*viewZoom;
            PositionLabels();
        }
        private void BuildLabels()
        {
            foreach(var device in RealityLineState.DeviceIds)
            {
                var label=new TextBlock{Text=RealityLineState.Title(device)+" · 미관측",FontSize=10,
                    Foreground=Brushes.WhiteSmoke,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=135};
                var box=new Border{Child=label,Padding=new Thickness(5,2,5,2),CornerRadius=new CornerRadius(4),
                    BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Neutral),
                    Background=new SolidColorBrush(Color.FromArgb(223,21,32,43))};
                labelText.Add(device,label);labelBoxes.Add(device,box);labels.Children.Add(box);
            }
            PositionLabels();
        }
        internal void SelectDevice(string? device)
        {
            selectedDevice=device;
            foreach(var pair in labelBoxes)
                pair.Value.BorderThickness=new Thickness(pair.Key==selectedDevice?2:1);
            PositionLabels();
        }
        internal void RefreshLabels()=>PositionLabels();
        private void PositionLabels()
        {
            if(viewport.ActualWidth<=0 || viewport.ActualHeight<=0 || camera.Width<=0)return;
            Vector3D forward=camera.LookDirection;forward.Normalize();
            Vector3D right=Vector3D.CrossProduct(forward,camera.UpDirection);right.Normalize();
            Vector3D up=Vector3D.CrossProduct(right,forward);up.Normalize();
            Point3D center=camera.Position+camera.LookDirection;
            double scale=viewport.ActualWidth/camera.Width;
            var occupied=new List<Rect>();
            foreach(var pair in labelAnchors)
            {
                if(!labelBoxes.TryGetValue(pair.Key,out var box))continue;
                Vector3D relative=pair.Value-center;
                double x=viewport.ActualWidth/2+Vector3D.DotProduct(relative,right)*scale;
                double y=viewport.ActualHeight/2-Vector3D.DotProduct(relative,up)*scale;
                box.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                var size=box.DesiredSize;
                if(x<0||y<0||x>viewport.ActualWidth||y>viewport.ActualHeight){box.Visibility=Visibility.Collapsed;continue;}
                box.Visibility=Visibility.Visible;
                double left=Math.Max(2,Math.Min(viewport.ActualWidth-size.Width-2,x-size.Width/2));
                double top=Math.Max(2,Math.Min(viewport.ActualHeight-size.Height-2,y-size.Height-4));
                var candidate=new Rect(left,top,size.Width,size.Height);
                for(int i=0;i<5 && occupied.Any(r=>r.IntersectsWith(candidate));i++)
                {
                    top=Math.Max(2,Math.Min(viewport.ActualHeight-size.Height-2,top+(i%2==0?1:-1)*(i+1)*(size.Height+3)));
                    candidate=new Rect(left,top,size.Width,size.Height);
                }
                if(occupied.Any(r=>r.IntersectsWith(candidate)) && pair.Key!=selectedDevice){box.Visibility=Visibility.Collapsed;continue;}
                occupied.Add(candidate);Canvas.SetLeft(box,left);Canvas.SetTop(box,top);
            }
        }

        private Material Material(Color color)
        {
            if(materialCache.TryGetValue(color,out var cached))return cached;
            var group=new MaterialGroup();
            group.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
            // Diffuse-only for painted floor, case, cables and fasteners; specular pass for exposed metal only.
            if((color.R>=125 && color.R<=185 && color.B>color.R+6 && color.G>color.R+3) || color==Steel)
                group.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(85,230,239,245)),30));
            group.Freeze();materialCache[color]=group;return group;
        }
        private GeometryModel3D Add(MeshGeometry3D mesh, Material material, Model3DGroup parent, string? device=null)
        {
            var model=new GeometryModel3D(mesh,material){BackMaterial=material};
            parent.Children.Add(model);
            if(device!=null) hitMap[model]=device;
            return model;
        }
        private void AddSolid(MeshGeometry3D source,Color color,Model3DGroup parent,string? device)
        {
            var key=(parent,device,color);
            if(!staticMeshes.TryGetValue(key,out var mesh))
            {
                mesh=new MeshGeometry3D();staticMeshes.Add(key,mesh);var model=Add(mesh,Material(color),parent,device);model.BackMaterial=null;staticModels.Add(model);
            }
            int offset=mesh.Positions.Count;
            foreach(var p in source.Positions)mesh.Positions.Add(p);
            foreach(var n in source.Normals)mesh.Normals.Add(n);
            foreach(var i in source.TriangleIndices)mesh.TriangleIndices.Add(offset+i);
        }
        internal int StaticMeshBatchCount=>staticMeshes.Count;
        internal int StaticTriangleCount=>staticMeshes.Values.Sum(mesh=>mesh.TriangleIndices.Count/3);
        private static MeshGeometry3D Cube(double x,double y,double z,double w,double h,double d)
        {
            var p=new Point3D[]
            {
                new(x,y,z),new(x+w,y,z),new(x+w,y+h,z),new(x,y+h,z),
                new(x,y,z+d),new(x+w,y,z+d),new(x+w,y+h,z+d),new(x,y+h,z+d)
            };
            var mesh=new MeshGeometry3D();
            int[][] faces={new[]{0,3,2,1},new[]{4,5,6,7},new[]{0,4,7,3},new[]{1,2,6,5},new[]{0,1,5,4},new[]{3,7,6,2}};
            foreach(var face in faces)
            {
                int n=mesh.Positions.Count;
                var normal=Vector3D.CrossProduct(p[face[1]]-p[face[0]],p[face[2]]-p[face[0]]);
                normal.Normalize();
                foreach(int index in face){mesh.Positions.Add(p[index]);mesh.Normals.Add(normal);}
                foreach(int i in new[]{0,1,2,0,2,3})mesh.TriangleIndices.Add(n+i);
            }
            mesh.Freeze(); return mesh;
        }
        private void Box(string? device,double x,double y,double z,double w,double h,double d,Color color,Model3DGroup? parent=null) =>
            AddSolid(Cube(x,y,z,w,h,d),color,parent??world,device);
        private void BevelBox(string? device,double x,double y,double z,double w,double h,double d,double bevel,Color color,Model3DGroup? parent=null)
        {
            double b=Math.Min(bevel,Math.Min(w,Math.Min(h,d))*.22);
            if(b<=.001){Box(device,x,y,z,w,h,d,color,parent);return;}
            var mesh=new MeshGeometry3D();
            Point3D[] Ring(double yy,double inset)
            {
                double a=x+inset,c=x+w-inset,e=z+inset,f=z+d-inset,cut=b*.65;
                return new[]{new Point3D(a+cut,yy,e),new Point3D(c-cut,yy,e),new Point3D(c,yy,e+cut),new Point3D(c,yy,f-cut),
                    new Point3D(c-cut,yy,f),new Point3D(a+cut,yy,f),new Point3D(a,yy,f-cut),new Point3D(a,yy,e+cut)};
            }
            var rings=new[]{Ring(y,b*.35),Ring(y+b,0),Ring(y+h-b,0),Ring(y+h,b*.35)};
            void Face(params Point3D[] points)
            {
                var n=Vector3D.CrossProduct(points[1]-points[0],points[2]-points[0]);n.Normalize();
                int offset=mesh.Positions.Count;
                foreach(var point in points){mesh.Positions.Add(point);mesh.Normals.Add(n);}
                for(int i=1;i<points.Length-1;i++){mesh.TriangleIndices.Add(offset);mesh.TriangleIndices.Add(offset+i);mesh.TriangleIndices.Add(offset+i+1);}
            }
            for(int ring=0;ring<rings.Length-1;ring++)for(int i=0;i<8;i++)
                Face(rings[ring][i],rings[ring+1][i],rings[ring+1][(i+1)%8],rings[ring][(i+1)%8]);
            Face(rings[0]);Face(rings[3].Reverse().ToArray());
            mesh.Freeze();AddSolid(mesh,color,parent??world,device);
        }
        private void Mount(string? device,double x,double z,double size=.36)
        {
            Box(device,x-size/2,.012,z-size/2,size,.065,size,Dark);
            foreach(double dx in new[]{-size*.3,size*.3})foreach(double dz in new[]{-size*.3,size*.3})
                Cylinder(device,new Point3D(x+dx,.077,z+dz),new Point3D(x+dx,.11,z+dz),.033,Steel);
        }

        private void Cylinder(string? device,Point3D start,Point3D end,double radius,Color color,Model3DGroup? parent=null,double? endRadius=null)
        {
            Vector3D axis=end-start; axis.Normalize();
            Vector3D u=Vector3D.CrossProduct(axis,Math.Abs(axis.Y)<0.9?new Vector3D(0,1,0):new Vector3D(1,0,0));u.Normalize();
            Vector3D v=Vector3D.CrossProduct(axis,u);v.Normalize();
            var mesh=new MeshGeometry3D();
            // Small cylinders are far below several screen pixels in the normal full-line view.
            int segments=radius>=.22?24:radius>=.12?16:radius>=.075?12:8;
            for(int i=0;i<segments;i++)
            {
                Vector3D R(int n) => radius*(Math.Cos(n*2*Math.PI/segments)*u+Math.Sin(n*2*Math.PI/segments)*v);
                var a=R(i); var b=R(i+1); var ae=a*(endRadius??radius)/radius;var be=b*(endRadius??radius)/radius;
                int k=mesh.Positions.Count;
                foreach(var point in new[]{start+a,start+b,end+be,end+ae})mesh.Positions.Add(point);
                var na=a;na.Normalize();var nb=b;nb.Normalize();
                foreach(var normal in new[]{na,nb,nb,na})mesh.Normals.Add(normal);
                foreach(int j in new[]{0,1,2,0,2,3})mesh.TriangleIndices.Add(k+j);
                k=mesh.Positions.Count;
                foreach(var point in new[]{start,start+b,start+a,end,end+ae,end+be})mesh.Positions.Add(point);
                foreach(var normal in new[]{-axis,-axis,-axis,axis,axis,axis})mesh.Normals.Add(normal);
                foreach(int j in new[]{0,1,2,3,4,5})mesh.TriangleIndices.Add(k+j);
            }
            mesh.Freeze();AddSolid(mesh,color,parent??world,device);
        }
        private void Lamp(string device,double x,double y,double z,double w=.18)
        {
            var brush=new SolidColorBrush(Neutral);lamps.Add(device,brush);
            var m=new MaterialGroup();m.Children.Add(new DiffuseMaterial(brush));m.Children.Add(new EmissiveMaterial(brush));
            Add(Cube(x,y,z,w,.14,.12),m,world,device);
        }
        private void DrawFloor()
        {
            Box(null,-8.3,-.12,-4.3,16.6,.12,8.6,Color.FromRgb(53,65,73));
            // Painted concrete and static ground-contact shading, not an active shadow renderer.
            foreach(double x in new[]{-7.0,-5.4,.3,6.1})
                Box(null,x-.95,.006,-3.48,1.9,.008,1.9,Color.FromRgb(41,52,61));
            Box(null,-6.21,.006,-1.05,12.42,.008,2.1,Color.FromRgb(39,51,60));
            for(int x=-8;x<=8;x++)Box(null,x,.018,-4.2,.008,.004,8.4,Color.FromRgb(68,82,90));
            for(int z=-4;z<=4;z++)Box(null,-8.2,.018,z,16.4,.004,.008,Color.FromRgb(68,82,90));
            foreach(double z in new[]{-1.35,1.35})Box(null,-6.4,.026,z,12.8,.013,.035,Color.FromRgb(180,145,71));
            var yellow=Color.FromRgb(195,154,53);
            for(int i=0;i<12;i++)
            {
                if(i%2==0)
                {
                    Box(null,-6.55+i*.232,.028,1.57,.232,.016,.13,yellow);
                    Box(null,-6.55+i*.232,.028,3.55,.232,.016,.13,yellow);
                }
            }
            for(int i=0;i<9;i++)if(i%2==0)
            {
                Box(null,-6.55,.028,1.57+i*.23,.13,.016,.23,yellow);
                Box(null,-3.9,.028,1.57+i*.23,.13,.016,.23,yellow);
            }
        }

        private void DrawConveyor()
        {
            const string d="conveyor-mock";
            var anodized=Color.FromRgb(177,192,200);
            var charcoal=Color.FromRgb(47,62,72);
            BevelBox(d,-6.1,.68,-.79,12.2,.22,1.58,.035,Black);
            foreach(double z in new[]{-.91,.79})
            {
                Box(d,-6.2,.92,z,12.4,.16,.12,Steel);
                Box(d,-6.2,.96,z+.02,12.4,.037,.08,anodized);
                Box(d,-6.2,.59,z,12.4,.10,.105,charcoal);
                Box(d,-6.1,1.21,z,12.2,.075,.045,Steel);
                foreach(double x in new[]{-5.7,-2.8,0,2.8,5.7})
                {
                    Mount(d,x+.075,z+.07);
                    Box(d,x,.10,z,.15,.78,.14,Steel);
                    Box(d,x+.035,.29,z+.018,.045,.48,.025,Dark);
                    Box(d,x-.055,1.08,z+.005,.105,.15,.105,Dark);
                    Cylinder(d,new Point3D(x+.08,.27,z+.06),new Point3D(x+.48,.76,z+.06),.043,Steel);
                }
            }
            foreach(double x in new[]{-5.65,-2.75,.05,2.85,5.75})
            {
                Box(d,x,.28,-.84,.11,.10,1.65,Steel);
                Cylinder(d,new Point3D(x,.36,-.78),new Point3D(x,.69,.68),.038,charcoal);
            }
            // Roller sleeves and bearings, underside drive and cable management.
            for(double x=-5.9;x<=5.95;x+=.31)
            {
                Cylinder(d,new Point3D(x,.98,-.78),new Point3D(x,.98,.78),.103,anodized);
                Cylinder(d,new Point3D(x,.98,.77),new Point3D(x,.98,.84),.061,charcoal);
            }
            BevelBox(d,-4.95,.33,.94,.74,.38,.37,.055,Blue);
            Cylinder(d,new Point3D(-4.45,.51,1.31),new Point3D(-4.45,.51,1.53),.18,Dark);
            Cylinder(d,new Point3D(-4.45,.51,1.53),new Point3D(-4.45,.51,1.62),.13,Steel);
            for(int i=0;i<5;i++)Box(d,-4.9+i*.115,.67,1.0,.04,.042,.26,Dark);
            Box(d,-4.2,.37,.94,8.6,.075,.16,Black);
            Cylinder(d,new Point3D(-4.15,.43,1.02),new Point3D(4.4,.43,1.02),.028,Orange);
            BevelBox(d,-3.4,.83,.98,.37,.32,.26,.035,Dark);
            Cylinder(d,new Point3D(-3.2,1.13,1.11),new Point3D(-3.2,1.19,1.11),.075,Red);
            Lamp(d,-4.62,.75,1.15);
        }

        private void DrawRobot()
        {
            const string d="robot-mock";
            BevelBox(d,-6.08,.036,1.47,1.36,.19,1.36,.09,Dark);
            for(int i=0;i<8;i++)
            {
                double a=i*Math.PI/4;
                Cylinder(d,new Point3D(-5.4+.55*Math.Cos(a),.225,2.15+.55*Math.Sin(a)),
                    new Point3D(-5.4+.55*Math.Cos(a),.27,2.15+.55*Math.Sin(a)),.055,Steel);
            }
            Cylinder(d,new Point3D(-5.4,.23,2.15),new Point3D(-5.4,.41,2.15),.52,Dark);
            Cylinder(d,new Point3D(-5.4,.41,2.15),new Point3D(-5.4,1.22,2.15),.35,Orange);
            var moving=new Model3DGroup{Transform=robotJoint};world.Children.Add(moving);
            var a0=new Point3D(-5.4,1.22,2.15);var b=new Point3D(-4.85,2.45,1.6);var c=new Point3D(-4,1.8,.85);
            Cylinder(d,new Point3D(-5.77,1.24,2.15),new Point3D(-5.03,1.24,2.15),.39,Dark,moving);
            Cylinder(d,new Point3D(-5.79,1.24,2.15),new Point3D(-5.7,1.24,2.15),.28,Orange,moving);
            Cylinder(d,a0,b,.25,Orange,moving,.19);
            Cylinder(d,b,c,.205,Orange,moving,.135);
            Cylinder(d,new Point3D(b.X-.31,b.Y,b.Z),new Point3D(b.X+.31,b.Y,b.Z),.29,Dark,moving);
            Cylinder(d,new Point3D(b.X+.31,b.Y,b.Z),new Point3D(b.X+.38,b.Y,b.Z),.20,Steel,moving);
            Cylinder(d,new Point3D(c.X-.20,c.Y,c.Z),new Point3D(c.X+.20,c.Y,c.Z),.16,Dark,moving);
            Cylinder(d,c,new Point3D(-4,1.48,.85),.11,Steel,moving);
            // External energy cable follows the arm; geometry stays within the animated group.
            var cableA=new Point3D(-5.52,1.55,2.34);
            var cableB=new Point3D(-5.17,2.44,1.91);
            var cableC=new Point3D(-4.78,2.61,1.78);
            var cableD=new Point3D(-3.93,1.92,1.05);
            Cylinder(d,cableA,cableB,.052,Black,moving);
            Cylinder(d,cableB,cableC,.052,Black,moving);
            Cylinder(d,cableC,cableD,.052,Black,moving);
            BevelBox(d,-4.27,1.37,.60,.54,.14,.49,.035,Dark,moving);
            Box(d,-4.26,1.16,.64,.085,.24,.26,Steel,moving);
            Box(d,-3.82,1.16,.64,.085,.24,.26,Steel,moving);
            Lamp(d,-5.56,.47,2.52);
            // The discharge support is a guarded chute, not a floating status icon.
            BevelBox(d,5.75,.15,1.9,1.33,.16,1.16,.03,Dark);
            foreach(double x in new[]{5.82,6.9})foreach(double z in new[]{1.96,2.91})
                Box(d,x,.045,z,.095,.16,.095,Steel);
            Box(d,5.76,.31,1.93,.10,.12,1.1,Steel);
            Box(d,6.96,.31,1.93,.1,.12,1.1,Steel);
            for(int i=0;i<5;i++)Box(d,5.89+i*.208,.32,2.02,.15,.04,.86,Steel);
        }

        private void DrawPrinter()
        {
            const string d="printer";
            foreach(double x in new[]{-.66,1.17})foreach(double z in new[]{-3.1,-1.78}){Mount(d,x,z,.22);Box(d,x,.08,z,.10,.78,.1,Steel);}
            Box(d,-.75,.84,-3.2,2.15,.10,1.67,Steel);
            BevelBox(d,-.68,.94,-3.13,2.0,1.08,1.45,.08,Color.FromRgb(203,210,214));
            BevelBox(d,-.7,1.02,-1.72,2.04,.77,.075,.025,Dark);
            // Service door, glass display, rows of physical keys and the actual dispensing slot.
            Box(d,-.55,1.15,-1.638,1.12,.53,.027,Black);
            Box(d,-.48,1.21,-1.605,.98,.4,.023,Color.FromRgb(72,84,91));
            Box(d,-.49,1.39,-1.572,.97,.064,.024,Black);
            Box(d,-.43,1.32,-1.548,.93,.030,.20,Steel);
            BevelBox(d,.63,1.46,-1.636,.51,.29,.041,.019,Black);
            Box(d,.68,1.51,-1.59,.4,.16,.018,Blue);
            for(int i=0;i<3;i++)Cylinder(d,new Point3D(.71+i*.14,1.27,-1.64),new Point3D(.71+i*.14,1.27,-1.58),.043,i==0?Green:Steel);
            for(int i=0;i<8;i++)Box(d,1.24,1.17+i*.071,-2.85,.035,.022,.45,Dark);
            Box(d,-.37,1.32,-1.41,.80,.026,.39,Colors.WhiteSmoke);
            for(double x=-.29;x<.35;x+=.06)Box(d,x,1.35,-1.35,.022,.008,.25,Black);
            Lamp(d,1.01,1.92,-1.69);
        }

        private void DrawReader()
        {
            const string d="reader";
            foreach(double z in new[]{-1.18,1.02})
            {
                Mount(d,3.22,z+.04);
                Box(d,3.13,.11,z,.16,2.57,.16,Steel);
                Box(d,3.15,.23,z+.017,.035,2.26,.018,Dark);
            }
            Box(d,3.025,2.64,-1.18,.36,.18,2.37,Steel);
            Box(d,3.085,2.54,-.46,.22,.12,.92,Dark);
            BevelBox(d,2.92,2.19,-.38,.63,.37,.75,.063,Black);
            Cylinder(d,new Point3D(3.24,2.19,0),new Point3D(3.24,2.10,0),.19,Dark);
            Cylinder(d,new Point3D(3.24,2.10,0),new Point3D(3.24,2.07,0),.13,Color.FromRgb(57,104,129));
            for(int i=0;i<4;i++)Box(d,3.00+i*.13,2.3,.36,.068,.06,.022,Steel);
            Cylinder(d,new Point3D(3.45,2.43,.38),new Point3D(3.32,2.8,.45),.041,Black);
            Lamp(d,3.34,2.49,.39);
        }

        private void DrawSensor()
        {
            const string d="sensor-mock";
            foreach(double z in new[]{-.99,.94})
            {
                Box(d,-2.32,.88,z,.08,.38,.1,Steel);
                Box(d,-2.39,1.22,z-.05,.23,.21,.18,Orange);
            }
            Lamp(d,-2.3,1.3,1.12,.09);
        }
        private void DrawCabinets()
        {
            const string plc="plc-mock", pc="pc-mock";
            BevelBox(plc,5.46,.06,-3.33,1.50,2.33,1.12,.035,Color.FromRgb(159,172,179));
            BevelBox(plc,5.52,.16,-2.205,1.38,2.12,.04,.018,Ivory);
            BevelBox(plc,5.64,1.34,-2.155,1.10,.61,.049,.025,Dark);
            Box(plc,5.73,1.45,-2.10,.72,.37,.021,Blue);
            for(int i=0;i<3;i++)Box(plc,5.81,1.53+i*.083,-2.074,.51,.024,.011,Steel);
            foreach(double y in new[]{.39,1.62})Box(plc,5.5,y,-2.13,.075,.16,.07,Dark);
            Box(plc,6.73,.7,-2.15,.08,.38,.08,Black);
            for(int i=0;i<8;i++)Box(plc,5.64,.28+i*.054,-2.159,.64,.019,.025,Dark);
            Cylinder(plc,new Point3D(5.89,.98,-2.105),new Point3D(5.89,.98,-2.04),.059,Red);
            for(int i=0;i<2;i++)Cylinder(plc,new Point3D(6.15+i*.2,.98,-2.105),new Point3D(6.15+i*.2,.98,-2.04),.045,Steel);
            Cylinder(plc,new Point3D(6.68,2.38,-2.62),new Point3D(6.68,2.62,-2.62),.073,Dark);
            Lamp(plc,5.65,2.03,-2.09);
            // Industrial touch workstation with a rugged screen and keyboard shelf.
            foreach(double x in new[]{-7.2,-5.83})foreach(double z in new[]{-3.32,-2.24}){Mount(pc,x,z,.23);Box(pc,x,.10,z,.11,.92,.11,Steel);}
            BevelBox(pc,-7.34,1.02,-3.43,1.82,.10,1.36,.035,Steel);
            BevelBox(pc,-7.1,.18,-3.19,1.35,.79,.83,.06,Dark);
            Box(pc,-6.62,1.10,-3.02,.12,.34,.12,Steel);
            BevelBox(pc,-7.19,1.42,-3.10,1.28,.80,.14,.048,Black);
            Box(pc,-7.08,1.54,-2.947,1.06,.55,.027,Color.FromRgb(37,87,115));
            for(int i=0;i<3;i++)Box(pc,-6.97,1.65+i*.12,-2.912,.62,.027,.011,Steel);
            BevelBox(pc,-6.99,1.13,-2.7,.95,.072,.41,.018,Dark);
            for(int row=0;row<3;row++)for(int col=0;col<10;col++)
                Box(pc,-6.94+col*.085,1.205,-2.67+row*.097,.058,.014,.067,Steel);
            Lamp(pc,-5.85,1.12,-2.22);
        }

        private void BuildProduct()
        {
            var material=new MaterialGroup();material.Children.Add(new DiffuseMaterial(productBrush));
            material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(70,255,255,255)),15));
            Add(Cube(-.42,1.12,-.32,.84,.48,.64),material,product);
            Box(null,-.38,1.606,-.28,.65,.012,.43,Colors.WhiteSmoke,product);
            Box(null,-.045,1.602,-.32,.08,.012,.64,Color.FromRgb(166,118,62),product);
            var statusMaterial=new MaterialGroup();statusMaterial.Children.Add(new DiffuseMaterial(productStatusBrush));
            statusMaterial.Children.Add(new EmissiveMaterial(productStatusBrush));
            Add(Cube(.38,1.22,-.25,.046,.22,.5),statusMaterial,product);
            for(int i=0;i<9;i++)Box(null,-.31+i*.055,1.624,-.22,(i%3==0?.034:.017),.009,.29,Black,product);
            product.Transform=productPosition;
        }
        internal void Reset()
        {
            foreach(var lamp in lamps.Values)lamp.Color=Neutral;
            foreach(var pair in labelText){pair.Value.Text=RealityLineState.Title(pair.Key)+" · 미관측";labelBoxes[pair.Key].BorderBrush=new SolidColorBrush(Neutral);}PositionLabels();
            world.Children.Remove(product);
            currentJob=null;productX=-5.4;productZ=0;robotAngle=0;
            if(robotJoint.Rotation is AxisAngleRotation3D axis){axis.BeginAnimation(AxisAngleRotation3D.AngleProperty,null);axis.Angle=0;}
            productPosition.BeginAnimation(TranslateTransform3D.OffsetXProperty,null);
            productPosition.BeginAnimation(TranslateTransform3D.OffsetZProperty,null);
            productPosition.OffsetX=productX;productPosition.OffsetZ=productZ;
            productStatusBrush.Color=Neutral;
        }
        internal void Observe(LabelSuite.LineEvent item,bool updateLayout=true)
        {
            if(lamps.TryGetValue(item.Device,out var lamp))
                lamp.Color=RealityLineState.Level(item.State) switch {"danger"=>Red,"success"=>Green,"idle"=>Neutral,_=>Colors.DeepSkyBlue};
            if(labelText.TryGetValue(item.Device,out var name)){name.Text=RealityLineState.Title(item.Device)+" · "+RealityLineState.StateText(item.State);labelBoxes[item.Device].BorderBrush=new SolidColorBrush(lamps[item.Device].Color);if(updateLayout)PositionLabels();}
            if(currentJob!=item.Job)
            {
                currentJob=item.Job;productStatusBrush.Color=Neutral;
                if(!world.Children.Contains(product))world.Children.Add(product);
                SetPosition(-5.4,0,false);
            }
            double? x=null;double z=0;
            switch(item.Device)
            {
                case "robot-mock" when item.State=="load": x=-5.4;break;
                case "conveyor-mock" when item.State=="move": x=-2.2;break;
                case "sensor-mock" when item.State=="present": x=-2.2;break;
                case "plc-mock" when item.State=="request": x=-.7;break;
                case "printer": x=.2;break;
                case "reader": x=3.3;break;
                case "plc-mock" when item.State=="OK" || item.State=="NG":
                    x=5.3;productStatusBrush.Color=item.State=="OK"?Green:Red;break;
                case "robot-mock" when item.State=="pack" || item.State=="reject": x=6.3;z=2.1;break;
            }
            if(x.HasValue)SetPosition(x.Value,z,item.Device=="conveyor-mock" && item.State=="move" && MotionEnabled);
            if(item.Device=="robot-mock" && robotJoint.Rotation is AxisAngleRotation3D axis)
            {
                var angle=item.State=="load"?-25:item.State=="reject"?23:item.State=="pack"?12:0;robotAngle=angle;
                if(MotionEnabled)axis.BeginAnimation(AxisAngleRotation3D.AngleProperty,new DoubleAnimation(angle,TimeSpan.FromMilliseconds(150)){FillBehavior=FillBehavior.HoldEnd});
                else {axis.BeginAnimation(AxisAngleRotation3D.AngleProperty,null);axis.Angle=angle;}
            }
        }
        private void SetPosition(double x,double z,bool animate)
        {
            double fromX=productPosition.OffsetX,fromZ=productPosition.OffsetZ;
            productPosition.BeginAnimation(TranslateTransform3D.OffsetXProperty,null);
            productPosition.BeginAnimation(TranslateTransform3D.OffsetZProperty,null);
            productX=x;productZ=z;productPosition.OffsetX=productX;productPosition.OffsetZ=productZ;
            if(animate)
            {
                productPosition.BeginAnimation(TranslateTransform3D.OffsetXProperty,new DoubleAnimation(fromX,x,TimeSpan.FromMilliseconds(110)){FillBehavior=FillBehavior.Stop});
                productPosition.BeginAnimation(TranslateTransform3D.OffsetZProperty,new DoubleAnimation(fromZ,z,TimeSpan.FromMilliseconds(110)){FillBehavior=FillBehavior.Stop});
            }
        }
        private void HitDevice(object sender,MouseButtonEventArgs args)
        {
            VisualTreeHelper.HitTest(viewport,null,result=>
            {
                if(result is RayMeshGeometry3DHitTestResult hit && hit.ModelHit is GeometryModel3D geometry &&
                    hitMap.TryGetValue(geometry,out var device)){DeviceSelected?.Invoke(device);return HitTestResultBehavior.Stop;}
                return HitTestResultBehavior.Continue;
            },new PointHitTestParameters(args.GetPosition(viewport)));
        }
    }
}
