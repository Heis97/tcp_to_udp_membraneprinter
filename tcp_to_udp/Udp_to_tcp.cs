using DirectShowLib;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Emgu.CV.Util;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Formats.Asn1;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using WinRT.Interop;
using System.Diagnostics;

using Encoder = System.Drawing.Imaging.Encoder;
using System.Reflection;
using Emgu.CV.Stitching;
using Windows.Media.Protection.PlayReady;

namespace tcp_to_udp
{
    partial class Udp_to_tcp
    {

        private static bool[] _isStreaming = new bool[3];
        // Камеры через DirectShow: кадры MJPG от камеры уходят в UDP как есть (CameraMjpg.cs)
        private static CameraMjpg[] _cameras = new CameraMjpg[3];

        TCPclient tcp_client_main;
        int device_numb = 0;
        int string_sec_remain = 0;
        int port_main = 6000;
        string ip_main = "192.168.1.200";

        long last_ms = 0;
        bool host_send = false;

        UdpClient udp_client1;
        IPEndPoint udp_addres_1;
        Thread udp_thread = null;

        UdpClient udp_client2;
        IPEndPoint udp_addres_2;
        Thread udp_thread_2 = null;

        Thread server_thread1 = null;
        TCPserver _TCPserver1 = null;

        Thread server_thread2 = null;
        TCPserver _TCPserver2 = null;

        Thread[] cams_thr = new Thread[3];

        long last_time_1 = DateTime.Now.Ticks;
        long last_time_2 = DateTime.Now.Ticks;

        long start_time = DateTime.Now.Ticks;

        bool initing1 = false;
        bool initing2 = false;


        volatile int[] ports_cam_orig = { 5000, 5001, 5002 };//bef, aft, pound
        volatile int[] ports_cam = { 5000, 5001, 5002 };


        //int[] ports_cam = { 5000, 5001, 5002 };

        List<string> coms1 = new List<string>();
        List<string> coms2 = new List<string>();

        List<Command> commands1 = new List<Command>();
        List<Command> commands2 = new List<Command>();
        long command_counter1 = 0;
        long command_counter2 = 0;








        StepperPrinter printer = new StepperPrinter();

        public void connect_udp_all()
        {
            //var settins_string = load_obj<SettingsString>("settings_printer.json");
            //ports_cam = settins_string.ports_cam;
            //ListAllCamerasButton_Click();
            //var set_test = new SettingsString();
            //set_test.ports_cam = ports_cam;
            //save_obj("settings_printer2.json", set_test);
            device_numb = 0;
            tcp_client_main = null;

            udp_client1 = null;
            GC.Collect();
            udp_client1 = new UdpClient(50000);
            string ip1 = "192.168.10.212";
            var port_udp1 = 52000;
            udp_addres_1 = new IPEndPoint(IPAddress.Parse(ip1), port_udp1);
            udp_client1.Connect(udp_addres_1);

            // Мембранный принтер: плата 2 (NUM_BOARD 2) — стол A/B, головки 4–6
            udp_client2 = null;
            try
            {
                udp_client2 = new UdpClient(port_local2);
                udp_addres_2 = new IPEndPoint(IPAddress.Parse(ip2), port_udp2);
                udp_client2.Connect(udp_addres_2);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Плата 2: не удалось открыть UDP-порт " + port_local2 + ": " + ex.Message);
                udp_client2 = null;
            }





            //commands1.Add(new Command(coms_str.Length + 1, "M588 A1"));

            /*for (int i = 0; i < 100; i++) commands1.Add(new Command( i, "M588 X"+i*5+" Y0 Z100 E100 W"+100*i));// J-" + ( Math.Round( i * 0.01,3)).ToString()));
            commands1.Add(new Command(100, "M588 A1"));
            commands1.Add(new Command(101, "M588 A1"));*/

            _TCPserver1 = new TCPserver(62000);
            server_thread1 = new Thread(_TCPserver1.startServer);
            server_thread1.Start();

            udp_thread = new Thread(recieve_udp_all);
            udp_thread.IsBackground = true;
            udp_thread.Start();

            /*var coms_str = StepperFrame.test();
            for (int i = 0; i < coms_str.Length; i++)
            {
                if(i==20) _TCPserver1.pushBuffer_in("M596 G1 A1 D0 C" + coms_str.Length + "\n");
                _TCPserver1.pushBuffer_in(coms_str[i] + '\n');
            }*/


            //tcp_client_main = new TCPclient();
            // Console.WriteLine("start con");
            // tcp_client_main.Connection(port_main, ip_main);

            //Process.Start("String_line4.exe");
            load_settings();


            Console.WriteLine("1 " + commands1.Count);

            //Console.WriteLine("start con done");
            // Fabion: камер нет
            //for (int i = 0; i < 3; i++) cams_thr[i] = start_cam(i, ports_cam[i]);
            while (true)
            {
                string? input = Console.ReadLine();
                if (input != null)
                {
                    _TCPserver1.pushBuffer_in(input + "\n");
                    //Console.WriteLine(input);
                }
            }
        }



        public static void show_delta_table(double[,,] table)
        {
            var im = new Image<Gray, byte>(table.GetLength(0), table.GetLength(1));
            for (int i = 0; i < im.Width; i++)
            {
                for (int j = 0; j < im.Height; j++)
                {
                    if (table[i, j, 0] != 0)
                    {
                        im.Data[i, j, 0] = 255;
                    }

                }
            }
            CvInvoke.Imshow("table", im);
            CvInvoke.WaitKey();
        }
















        public void load_commands(string[] coms)
        {
            foreach (var command in coms)
            {
                Console.WriteLine("command: " + command);
                if (command.Length > 3)
                {
                    if (command.Contains("num1"))
                    {
                        //Console.WriteLine("add com1: " + command);
                        var com_board = command.Replace("num1", "").Trim();
                        printer.note_direct_cmd(1, com_board);
                        note_home_cmd(1, com_board);
                        commands1.Add(new Command(command_counter1, com_board));
                        command_counter1++;
                    }
                    else if (command.Contains("num2"))
                    {
                        // Плата 2 не на связи — команду не ставим в очередь, иначе commands2 не опустеет
                        // и шлюз встанет (печать выбранными головками 1–3 при этом идёт)
                        if (!printer.board2_active)
                        {
                            Console.WriteLine("Плата 2 не на связи, команда пропущена: " + command);
                            continue;
                        }
                        var com_board = command.Replace("num2", "").Trim();
                        printer.note_direct_cmd(2, com_board);
                        note_home_cmd(2, com_board);
                        commands2.Add(new Command(command_counter2, com_board));
                        command_counter2++;
                    }
                    else if (command.Contains("main"))
                    {
                        exec_main_prog(command);
                    }
                }
            }
        }

        // Fabion: точка лазерной калибровки k (0..2) для АКТИВНОГО шприца.
        // Головы стоят в разных местах, поэтому к общим точкам calibrate_nossle_x/y/z[k]
        // прибавляется смещение этой головы calibrate_nossles_offset_x/y/z[шприц] (мм, машинные координаты).
        Point3d_GL calib_point(int k, double dz = 0)
        {
            var st = printer.settins_string;
            int t = printer.tool_active;
            double ox = t < st.calibrate_nossles_offset_x.Length ? st.calibrate_nossles_offset_x[t] : 0;
            double oy = t < st.calibrate_nossles_offset_y.Length ? st.calibrate_nossles_offset_y[t] : 0;
            double oz = t < st.calibrate_nossles_offset_z.Length ? st.calibrate_nossles_offset_z[t] : 0;
            return new Point3d_GL(st.calibrate_nossle_x[k] + ox, st.calibrate_nossle_y[k] + oy, st.calibrate_nossle_z[k] + oz + dz);
        }

        // скорости лазерной калибровки из settings_printer.json, мм/с
        double calib_vel_fast() { var v = printer.settins_string.laser_calibr_vel_fast; return v > 0 ? v : printer.jog_xyz_vel; }
        double calib_vel_slow() { var v = printer.settins_string.laser_calibr_vel_slow; return v > 0 ? v : printer.calibr_vel; }

        int calib_retry_x, calib_retry_y, calib_retry_z;
        DateTime calib_nohit_since = DateTime.MinValue;
        // Проверка пары краёв луча: расстояние между ними — ширина сопла + луча. Ложное срабатывание лазера
        // делает его больше. true — годится; false — повторить (или калибровка прервана после всех попыток).
        bool calib_edges_ok(string axis, double width, ref int retries)
        {
            double max_w = printer.settins_string.laser_calibr_max_width > 0 ? printer.settins_string.laser_calibr_max_width : 3;
            if (width <= max_w) return true;
            Console.WriteLine("калибровка " + axis + ": края луча слишком далеко друг от друга (" + width.ToString("F3") + " мм > " + max_w + "), похоже на ложное срабатывание");
            if (++retries > Math.Max(0, printer.settins_string.laser_calibr_retries))
                reset_nossle_calibration(axis + " не удалось после " + retries + " попыток");
            return false;
        }

        // Сброс состояния лазерной калибровки: при остановке и перед каждым новым запуском.
        // Иначе на плате остаются включённые флаги поиска (A/B/C), а у шлюза — счётчик этапа и
        // старые флаги «луч найден» (=2), и следующая калибровка проскакивает этапы.
        void reset_nossle_calibration(string reason)
        {
            if (printer.calibrating_nossle || printer.calibrate_nossle_stage_counter != 0)
                Console.WriteLine("калибровка сопла сброшена (" + reason + "), этап был " + printer.calibrate_nossle_stage_counter);
            printer.calibrating_nossle = false;
            printer.calibrate_nossle_stage_counter = 0;
            printer.calibrate_nossle_frames = new List<StepperFrame>();
            calib_retry_x = calib_retry_y = calib_retry_z = 0;
            printer.calibr_x = 0; printer.calibr_y = 0; printer.calibr_z = 0;   // до прихода новой телеметрии
            _TCPserver1.pushBuffer_in("num1 M589 A0 B0 C0" + "\n");            // выключить поиск по лучам на плате
            printer.cur_coordinate_system = printer.dest_coordinate_system;
            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
        }

        public void exec_main_prog(string command)
        {


            var com_board = command.Replace("main", "").Trim();
            if (membrane_exec(com_board)) return;      // мембранный принтер: M620–M626, M631, M639, M650–M656, M700
            if (command.Contains("M590") || command.Contains("M591"))
            {

                //Console.WriteLine("add com3: " + command);
                var command_af = com_board.Replace("  ", " ");
                command_af = command_af.Replace("  ", " ");
                var vars = command_af.Trim().Split(' ');

                if (vars.Length > 2)
                {
                    var ind_cam = Convert.ToInt32(vars[1]);
                    var val = Convert.ToInt32(vars[2]);
                    //Console.WriteLine(ind_cam + " " + val);
                    if (command.Contains("M590"))
                    {
                        if (ind_cam >= 0 && ind_cam < _cameras.Length && _cameras[ind_cam] != null)
                            _cameras[ind_cam].SetExposure(val);
                    }
                    else if (command.Contains("M591"))
                    {
                        ports_cam[ind_cam] = val;
                    }
                }
            }
            else if (command.Contains("M593"))
            {

                tcp_client_main.Connection(port_main, ip_main);
            }

            else if (command.Contains("M594"))
            {
                var val = val_from_command(com_board);

            }
            else if (command.Contains("M595"))
            {
                var val = val_from_command(com_board);

            }

            else if (command.Contains("M596")) // prog load
            {
                var com_re = com_board.Replace("M596 ", "").Trim();
                printer.prog_orig_commands.Add(com_re);

            }

            else if (command.Contains("M597"))// prog control
            {
                var val = val_from_command(com_board);
                Console.WriteLine("M597 val: " + val);
                if (val == 0)
                {
                    var frames_xyz_list = printer.convert_g_code_to_stepperframes(printer.prog_orig_commands.ToArray(), printer).ToList();
                    if (frames_xyz_list != null)
                    {
                        printer.start_main_alternate_prog(frames_xyz_list.ToArray());
                    }


                }
                else if (val == 1)
                {
                    printer.prog_state = StepperPrinter.programm_state.PAUSE;
                }
                else
                {
                    //load_commands(new string[] { "num1 M588 A0" });
                    load_commands(new string[] { "num1 M589 S" });
                    printer.prog_state = StepperPrinter.programm_state.STOP;
                    if (printer.calibrating_nossle) reset_nossle_calibration("M597 стоп");
                }
            }
            else if (command.Contains("M598")) // prog clear
            {
                printer.prog_commands = new List<StepperFrame>();
                printer.prog_orig_commands = new List<string>();
            }
            else if (command.Contains("M610"))//set jog vel
            {
                var val = val_from_command_d(com_board);
                printer.jog_xyz_vel = val;
            }

            else if (command.Contains("M611") && printer.all_steps_kinem == 0)//jog 
            {

                var val = val_from_command(com_board);
                var jog_orig = new List<StepperFrame>();
                var fr_cur = new StepperFrame(new Point3d_GL(0, 0, 0), 0, 0);
                fr_cur.vel = printer.jog_xyz_vel;
                jog_orig.Add(fr_cur);
                var fr_jog = fr_cur.clone();
                fr_jog.p_xyz = fr_jog.p_xyz.add_mask(val, printer.jog_len);
                jog_orig.Add(fr_jog);

                printer.cur_coordinate_system = StepperPrinter.coordinate_system.CURRENT;
                //offset_frame.p_xyz = new Point3d_GL(0, 0, 0);
                printer.start_main_alternate_prog(jog_orig.ToArray());


            }
            else if (command.Contains("M612"))//set_zero
            {
                var val = vals_from_command_d(com_board, 8);
                // девятое число 1 — запомнить и высоты выбранных головок (каждая выставлена вручную к своей точке)
                var nargs = com_board.Replace("  ", " ").Trim().Split(' ').Length - 1;
                var keep_heads = nargs >= 9 && vals_from_command_d(com_board, 9)[8] == 1 && val[6] == 1;
                //printer.offset_zero_pos[printer.tool_active] = 

                var cur_fr = printer.cur_frame.clone();
                var x = val[0];
                var y = val[1];
                var z = val[2];
                var e = val[3];

                var x_en = val[4];
                var y_en = val[5];
                var z_en = val[6];
                var e_en = val[7];

                if (x_en == 1) printer.offset_zero_pos[printer.tool_active].p_xyz.x = cur_fr.p_xyz.x - x;
                if (y_en == 1) printer.offset_zero_pos[printer.tool_active].p_xyz.y = cur_fr.p_xyz.y - y;
                if (z_en == 1) printer.offset_zero_pos[printer.tool_active].p_xyz.z = cur_fr.p_xyz.z - z;

                printer.tool_calibrated_manual[printer.tool_active] = true;
                if (keep_heads && printer.capture_manual_heights() > 0)
                {
                    save_printer_settings();
                    if (!printer.manual_heights_active())
                        Console.WriteLine("Высоты головок действуют при печати в ручной СК (M641 0)");
                }
                printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);

            }
            else if (command.Contains("M614"))//settings load
            {

                load_settings();
            }
            else if (command.Contains("M615"))//move zero p
            {

                var frames_xyz_list = new StepperFrame[]
                {
                                        new StepperFrame(printer.cur_frame.p_xyz-printer.offset_frame.p_xyz,0,printer.jog_xyz_vel),
                                        new StepperFrame(new Point3d_GL(),0,printer.jog_xyz_vel),
                };
                printer.start_main_alternate_prog(frames_xyz_list.ToArray());

            }
            else if (command.Contains("M616"))//remember_p 
            {
                var val = val_from_command(com_board);
                if (val >= 0 && val < printer.bed_calib_ps.Length)
                {
                    printer.bed_calib_ps[val] = printer.cur_frame;
                }

                if (val < 0)
                {
                    printer.bed_calib_vec = new Point3d_GL(0, 0, 1);
                }

                if (val > printer.bed_calib_ps.Length)
                {

                    var p1 = printer.bed_calib_ps[0].p_xyz;
                    var p2 = printer.bed_calib_ps[1].p_xyz;
                    var p3 = printer.bed_calib_ps[2].p_xyz;
                    var vecn = new Flat3d_GL(p1, p2, p3).n;
                    if (Math.Abs(vecn.z) > 0.5)
                    {
                        if (vecn.z < 0)
                        {
                            vecn.x *= -1;
                            vecn.y *= -1;
                            vecn.z *= -1;
                        }
                        printer.bed_calib_vec = new Point3d_GL(vecn.x, vecn.y, vecn.z);
                        Console.WriteLine("printer.bed_calib_vec: " + printer.bed_calib_vec);
                    }
                    else
                    {
                        Console.WriteLine("vecn.z < 0.5");
                    }

                }
            }

            else if (command.Contains("M617"))//set jog vel
            {
                var val = val_from_command(com_board);
                printer.koef_extrus = val / 100d;
            }

            else if (command.Contains("M618"))//set jog vel
            {
                var val = val_from_command(com_board);
                printer.koef_vel = val / 100d;
            }


            // M620–M626, M631 — мембранный принтер, см. MembraneGateway.cs
            else if (command.Contains("M632"))
            {
                var val = val_from_command(com_board);


            }


            else if (command.Contains("M636"))
            {
                var val = val_from_command(com_board);
                printer.cur_nossle_type = val;

            }

            else if (command.Contains("M637"))
            {
                var val = val_from_command(com_board);
                printer.cur_plate_type = val;

            }


            else if (command.Contains("M638"))
            {
                var val = vals_from_command_d(com_board, 3);
                printer.offset_nossle[printer.tool_active].p_xyz = new Point3d_GL(val[0], val[1], val[2]);

            }
            else if (command.Contains("M640"))
            {
                var val = val_from_command(com_board);
                switch (val)
                {
                    case 0: printer.cur_coordinate_system = StepperPrinter.coordinate_system.MANUAL; break;
                    case 1: printer.cur_coordinate_system = StepperPrinter.coordinate_system.AUTO; break;
                    case 2: printer.cur_coordinate_system = StepperPrinter.coordinate_system.CURRENT; break;
                    case 3: printer.cur_coordinate_system = StepperPrinter.coordinate_system.INTERNAL; break;
                }
            }
            else if (command.Contains("M641"))
            {
                var val = val_from_command(com_board);
                var manual_was = printer.manual_heights_active();
                switch (val)
                {
                    case 0: printer.dest_coordinate_system = StepperPrinter.coordinate_system.MANUAL; printer.cur_coordinate_system = StepperPrinter.coordinate_system.MANUAL; Console.WriteLine(printer.cur_coordinate_system); break;
                    case 1: printer.dest_coordinate_system = StepperPrinter.coordinate_system.AUTO; printer.cur_coordinate_system = StepperPrinter.coordinate_system.AUTO; break;
                }
                // высоты печати сменились (ручные ↔ лазер) — головки выровняются перед первым перемещением
                if (manual_was != printer.manual_heights_active() && StepperPrinter.heads_in(printer.print_mask) > 1)
                    printer.mask_aligned = false;
            }
            else if (command.Contains("M642"))
            {
                var val = val_from_command(com_board);
                switch (val)
                {
                    case 0: printer.table_out = false; break;
                    case 1: printer.table_out = true; break;
                }
            }
            else if (command.Contains("M643"))
            {
                var val = val_from_command(com_board);
                switch (val)
                {
                    case 0: printer.cover_up = false; break;
                    case 1: printer.cover_up = true; break;
                }
            }




            else if (command.Contains("M700"))//set all stop
            {
                printer.prog_state = StepperPrinter.programm_state.STOP;
                _TCPserver1.pushBuffer_in("num1 M589 S" + "\n");
                if (printer.calibrating_nossle) reset_nossle_calibration("M700 стоп");
                printer.main_alternately_commands_counter = printer.main_alternately_commands.Count + 1;
            }

            else if (command.Contains("M701"))//stop condition
            {
                var vals = vals_from_command(com_board, 6);

                printer.consider_wait_all_steps_kinem = vals[0];
                printer.consider_all_steps1 = vals[1];
                printer.consider_all_steps2 = vals[2];
                printer.consider_prog_done = vals[3];
                printer.consider_wait_en = vals[4];
                printer.consider_wait_term = vals[5];


            }
        }
        void recieve_udp_all()
        {
            while (true)
            {
                try
                {
                    recieve_udp_all_loop();
                    return;
                }
                catch (Exception ex)
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine("Ошибка в цикле приёма UDP: " + ex);
                    Console.ResetColor();
                    Thread.Sleep(500);
                }
            }
        }

        void recieve_udp_all_loop()
        {
            int count_ins = 0;

            long count_send1 = 0;
            long count_send2 = 0;
            bool err_con_tcp = false;




            // Fabion: картезианская кинематика, таблица дельты не нужна
            printer.bed_calib_vec = printer.bed_calib_vec.normalize();

            /*var prog_orig_commands = new List<string>()
            {
                "G92 X0 Y0 Z0 E0",
                "G1 X0 Y0 F600",
                "G1 X10 E0.1",
                "G1 X10 Y10 E0.2",
                "G1 X0 Y10 E0.3",
                "G1 X0 Y0 E0.4 F600",
                "G91",
                "G1 Z-10",
                "G90",
                "G92 X0 Y0 Z0 E0",
                "G1 X0 Y0 F600",
                "G1 X10 E0.1",
                "G1 X10 Y10 E0.2",
                "G1 X0 Y10 E0.3",
                "G1 X0 Y0 E0.4 F600",
            };

            var frames_xyz_test_2 = StepperFrame.convert_g_code_to_stepperframes(prog_orig_commands.ToArray(), printer);*/
            //prog_commands = StepperFrame.convert_g_code(frames_xyz_test_2, ref printer, offset_frame).ToList();

            /*prog_orig_commands = new List<string>()
            {
                "G1 X0 Y0 F600",
                "G1  X10",
                "G1 X10 Y10",
                "G1  X0 Y10 E1",
                "G1X0 Y0 Z0 E1",
                "G1 X0 Y0 F600",
                "G1  X10",
                "G1 X10 Y10",
                "G1  X0 Y10 E0",
                "G1X0 Y0 Z0 E1",

            };

            var frames_xyz_test_2 = StepperFrame.convert_g_code_to_stepperframes(prog_orig_commands.ToArray(), printer);
            prog_commands = StepperFrame.convert_g_code(frames_xyz_test_2, printer, offset_frame).ToList();*/
            //printer.delta_comp_test();

            //show_delta_table(printer.delta_fk_table_ps);
            //var p_abc_ik = printer.delta_ik(new Point3d_GL(0, 0, -174.72));
            //Console.WriteLine("ik: "+p_abc_ik);
            // printer.solve_fk(new long[] { 1000, 1000, 1000 });

            while (udp_client1 != null)
            {
                // Console.WriteLine("recive udp");
                int com_num = 0;
                bool parsed_val = false;

                //Console.Clear();
                //coms2 = new List<string>();

                if (_TCPserver1.connected)
                {
                    err_con_tcp = true;
                    //data =;
                    if (_TCPserver1.getBufferLen() > 3)
                    {
                        var data = _TCPserver1.getBuffer();
                        //Console.WriteLine("data bef: " + data);
                        data = data.Replace('\r', ' ');
                        var coms = data.Trim().Split('\n');
                        //Console.WriteLine("data: " + data);
                        load_commands(coms);

                    }
                }
                else
                {
                    if (err_con_tcp)
                    {
                        Console.WriteLine("not connected interface");
                        err_con_tcp = false;
                    }

                }

                if (udp_client1.Available > 0)
                {
                    //Console.WriteLine("udp_client1.Available > 0: " );
                    var res = udp_client1.Receive(ref udp_addres_1);

                    long dtime = DateTime.Now.Ticks - last_time_1;
                    last_time_1 = DateTime.Now.Ticks;

                    var cur_time_ms = DateTime.Now.Millisecond;

                    var dtime_ms = cur_time_ms - last_ms;

                    if (DateTime.Now.Millisecond > 500)
                    {
                        if (!host_send)
                        {
                            //Console.WriteLine(dtime_ms);
                            //var mes_serv = device_numb + "" + string_is_ending + "" + pound_is_ending;
                            //Console.WriteLine("send server " + mes_serv);
                            // tcp_client_main.send_mes(mes_serv);
                            host_send = true;
                        }
                    }
                    else
                    {
                        host_send = false;
                    }

                    if (dtime > 5000000)
                    {
                        initing1 = false;
                        Console.WriteLine("init 1 re:" + dtime + " " + (last_time_1 - start_time));
                    }


                    //Console.WriteLine(DateTime.Now.Ticks);
                    var mes = Encoding.ASCII.GetString(res);
                    //Console.WriteLine("res1: " + mes);
                    if (res != null)
                    {
                        if (_TCPserver1.connected)
                        {
                            //_TCPserver1.send_mes(mes);
                            var frame_out = printer.cur_frame.p_xyz.Clone();
                            //frame_out.z -= printer.comp_off_bed(frame_out);
                            
                            // мембранный принтер: какие головки печатают — 6 цифр
                            var tools = printer.mask_string();

                            var offs_intern = printer.comp_offset(StepperPrinter.coordinate_system.INTERNAL).p_xyz;

                            //Console.WriteLine(offs_intern);

                            var frame_out_cur = frame_out.Clone() - printer.offset_frame.p_xyz;
                            var frame_out_mash = frame_out.Clone() - offs_intern;
                            var frame_out_tool = frame_out.Clone() - printer.comp_offset(printer.dest_coordinate_system).p_xyz;

                            _TCPserver1.pushBuffer(mes + " " + tools + " " + frame_out_cur.ToString() + " " + frame_out_mash.ToString() + " " + frame_out_tool.ToString() +" "+printer.cur_coordinate_system+
                                // машинные координаты Z1 Z2 Z3 E1 E2 E3 (мм)
                                " " + fmt_mm(printer.head_z_mm(0)) + " " + fmt_mm(printer.head_z_mm(1)) + " " + fmt_mm(printer.head_z_mm(2)) +
                                " " + fmt_mm(printer.head_e_mm(0)) + " " + fmt_mm(printer.head_e_mm(1)) + " " + fmt_mm(printer.head_e_mm(2)) + "\n");
                        }
                        //Console.WriteLine(mes);
                        // Console.WriteLine("len1: " + coms1.Count);
                        var vars_from_mes = mes.Split(' ');
                        var cur_num_board = (long)Convert.ToInt32(vars_from_mes[1]);

                        //Console.WriteLine(vars_from_mes.Length);
                        if (vars_from_mes.Length >= 9)
                        {
                            //try
                            {
                                var ring_counter = (long)Convert.ToInt32(vars_from_mes[2]);
                                var cur_send = (long)Convert.ToInt32(vars_from_mes[3]);


                                membrane_board_state(1, vars_from_mes, cur_send);
                                if (vars_from_mes[4].Length == 5)
                                {
                                    printer.all_steps1 = Convert.ToInt32(vars_from_mes[4][0]) - 48;
                                    printer.all_steps_kinem = Convert.ToInt32(vars_from_mes[4][1]) - 48;
                                    printer.ring_buf_en = Convert.ToInt32(vars_from_mes[4][2]) - 48;
                                    printer.wait_en = Convert.ToInt32(vars_from_mes[4][3]) - 48;
                                    printer.wait_term1 = Convert.ToInt32(vars_from_mes[4][4]) - 48;   // шприц (Пельтье) на плате 1
                                    printer.wait_term = (printer.wait_term1 == 1 || printer.wait_term2 == 1) ? 1 : 0;

                                    //Console.WriteLine("1:" + vars_from_mes[4]);
                                }

                                if (cur_send == 0)
                                {

                                    //ring_en = Convert.ToInt32(vars_from_mes[6]);



                                    //ring_buf_en = Convert.ToInt32(vars_from_mes[6]);


                                    var nossle_calib_vals = vars_from_mes[10];
                                    printer.calibr_x = Convert.ToInt32(nossle_calib_vals[0]) - 48;
                                    printer.calibr_y = Convert.ToInt32(nossle_calib_vals[1]) - 48;
                                    printer.calibr_z = Convert.ToInt32(nossle_calib_vals[2]) - 48;
                                    // мембранный: луч лазера калибровки (вход calib_laser) перекрыт? цифра поля лазеров
                                    var las = vars_from_mes[6];
                                    var lch = printer.settins_string?.calib_laser == 1 ? 1 : 0;
                                    if (las.Length > lch && char.IsDigit(las[lch]))
                                        printer.beam_blocked = (las[lch] - '0') == (printer.settins_string?.laser_blocked_level ?? 1) ? 1 : 0;

                                    // Fabion: датчиков головок нет
                                }
                                var cur_prog_line_board = Convert.ToInt64(vars_from_mes[2]);
                                printer.ring_write_max1 = cur_prog_line_board;
                                printer.sync_lag = (int)Math.Clamp(printer.ring_write_max1 - printer.ring_write_max2, -100, 100);
                                //cur position-----------------------------------------------------------------
                                if (cur_send == 1)
                                {
                                    var cur_poses = new long[8];
                                    for (int i = 0; i < 8; i++)
                                    {
                                        cur_poses[i] = Convert.ToInt64(vars_from_mes[5 + i]);
                                    }


                                    // Fabion: X, Y, Z и E активного шприца
                                    printer.set_all_pos(cur_poses);

                                    printer.cur_frame = printer.solve_fk(printer.cur_pos);



                                    //Console.WriteLine(cur_frame.e);
                                    printer.cur_frame.p_xyz.z -= printer.comp_off_bed(printer.cur_frame.p_xyz);
                                    /**/
                                }


                                var commands_load = (commands1.Count == 0 && commands2.Count == 0 && _TCPserver1.buffer_out.Length == 0);
                                var printer_work =
                                    (printer.consider_all_steps1 == 1 && printer.all_steps1 == 1) ||
                                    (printer.consider_all_steps2 == 1 && printer.all_steps2 == 1) ||
                                    (printer.consider_wait_all_steps_kinem == 1 && printer.all_steps_kinem == 1) ||
                                    (printer.consider_prog_done == 1 && printer.ring_buf_en == 1) ||
                                    (printer.consider_wait_en == 1 && printer.wait_en == 1) ||
                                    (printer.consider_wait_term == 1 && printer.wait_term == 1);


                                //prog_work-----------------------------------------------------------------
                                /*if (prog_state == programm_state.MOVE && (cur_prog_line + safe_len_send_val < cur_prog_line_board || cur_prog_line < lookup_buf - safe_len_send_val))
                                {
                                    //Console.WriteLine(mes);
                                    if (cur_prog_line < prog_commands?.Count)
                                    {
                                        _TCPserver1.pushBuffer_in(prog_commands[cur_prog_line].get_command(printer) + "\n");
                                        cur_prog_line++;



                                    }
                                }

                                //jog work-----------------------------------------------------------------
                                if ((prog_state == programm_state.JOG && (cur_jog_line + safe_len_send_val < cur_prog_line_board || cur_jog_line < lookup_buf - safe_len_send_val))&& commands_load)
                                {
                                    if (cur_jog_line < jog_commands?.Count)
                                    {

                                        var com = jog_commands[cur_jog_line].get_command(printer);
                                        load_commands(new string[] { com });
                                        //Console.WriteLine("cur_prog_line_board: " + cur_prog_line_board + "; cur_jog_line: " + cur_jog_line+"/"+ jog_commands?.Count+"; "+com);

                                        cur_jog_line++;
                                    }
                                }*/

                                //alternately work-----------------------------------------------------------------
                                if (printer.prog_state == StepperPrinter.programm_state.ALTERNATELY)
                                {

                                    //Console.WriteLine("cur: "+all_steps_kinem + " " + all_steps1 + " " + all_steps2 + " " + ring_buf_en + " " + wait_en + " " + wait_term);
                                    //Console.WriteLine("con: " + consider_wait_all_steps_kinem + " " + consider_all_steps1 + " " + consider_all_steps2 + " " + consider_prog_done + " " + consider_wait_en + " " + consider_wait_term);
                                    if (commands_load && !printer_work)
                                    {
                                        if (printer.cur_alternately_line < printer.alternately_commands.Count)
                                        {

                                            var cur_alternately_line_internal = printer.alternately_commands[printer.cur_alternately_line].line_number;
                                            // кольцевые буферы обеих плат: подкачка — по отстающей
                                            var line_board = printer.board2_active ? Math.Min(cur_prog_line_board, printer.ring_write_max2) : cur_prog_line_board;
                                            var printer_ready_kinem = ((cur_alternately_line_internal + printer.safe_len_send_val < line_board || cur_alternately_line_internal < printer.lookup_buf - printer.safe_len_send_val));// && cur_alternately_line_internal < stop_len

                                            if (printer_ready_kinem || !printer.alternately_commands[printer.cur_alternately_line].kinematic)
                                            {
                                                if (printer.alternately_commands[printer.cur_alternately_line].reset_extr) printer.abs_pos_extr = 0;
                                                // кадр движения и команды буфера — обеим платам одной пачкой
                                                var coms_cur = printer.alternately_commands[printer.cur_alternately_line].get_commands(printer);
                                                load_commands(coms_cur);


                                                printer.consider_all_steps1 = printer.alternately_commands[printer.cur_alternately_line].consider_all_steps1;
                                                printer.consider_all_steps2 = printer.alternately_commands[printer.cur_alternately_line].consider_all_steps2;
                                                printer.consider_wait_all_steps_kinem = printer.alternately_commands[printer.cur_alternately_line].consider_wait_all_steps_kinem;
                                                printer.consider_wait_en = printer.alternately_commands[printer.cur_alternately_line].consider_wait_en;
                                                printer.consider_wait_term = printer.alternately_commands[printer.cur_alternately_line].consider_wait_term;
                                                printer.consider_prog_done = printer.alternately_commands[printer.cur_alternately_line].consider_prog_done;
                                                //Console.WriteLine("set: " + consider_wait_all_steps_kinem + " " + consider_all_steps1 + " " + consider_all_steps2 + " " + consider_prog_done + " " + consider_wait_en + " " + consider_wait_term);
                                                printer.cur_alternately_line++;

                                                if (printer.consider_prog_done == 1)
                                                {
                                                    //Console.WriteLine("set onsider_prog_done==1");
                                                }
                                                else
                                                {
                                                    // Console.WriteLine("set onsider_prog_done==0");
                                                }
                                            }
                                        }
                                        else
                                        {
                                            /*Console.WriteLine("consider_prog_done == 1 && ring_buf_en == 1 " + (consider_prog_done == 1 && ring_buf_en == 1));
                                            Console.WriteLine("printer_work: " + printer_work);
                                            Console.WriteLine("STOP; ring_buf_en:" + ring_buf_en+" "+ alternately_commands[cur_alternately_line-1].consider_prog_done+" "+(cur_alternately_line - 1));*/
                                            printer.prog_state = StepperPrinter.programm_state.STOP;
                                        }
                                    }



                                }

                                //main alternately work-----------------------------------------------------------------



                                //------
                                if (printer.main_alternately_commands_exec && printer.prog_state == StepperPrinter.programm_state.STOP && commands_load && !printer_work && printer.main_alternately_commands_counter < printer.main_alternately_commands.Count && !printer.calibrating_nossle)
                                {
                                    {
                                        if (printer.main_alternately_commands[printer.main_alternately_commands_counter][0].plate_num == 0)
                                        {

                                            var com = printer.main_alternately_commands[printer.main_alternately_commands_counter][0].get_command(printer);
                                            Console.WriteLine("main:" + printer.main_alternately_commands_counter + " " + printer.main_alternately_commands.Count + " " + com);
                                            exec_main_prog(com);
                                        }
                                        else
                                        {
                                            printer.cur_frame.e = printer.abs_pos_extr;
                                            printer.start_alternate_prog(printer.main_alternately_commands[printer.main_alternately_commands_counter].ToArray());
                                        }

                                        printer.main_alternately_commands_counter++;
                                    }

                                }

                                //delta calib_handler-----------------------------------------------------------------

                                // Fabion: калибровки дельты нет (M613 убрана), delta_calibr_en всегда false
                                if (printer.delta_calibr_en)
                                {
                                    var cur_delta_calib = Convert.ToInt32(vars_from_mes[8]);
                                    var cur_ring_buf_en = Convert.ToInt32(vars_from_mes[9]);
                                    var cur_homing = Convert.ToInt32(vars_from_mes[10]);



                                    if (printer.prev_homing - cur_homing == 1)
                                    {
                                        _TCPserver1.pushBuffer_in("num1 M589 Y80" + "\n");
                                        printer.delta_calibr_counter = 0;

                                        Console.WriteLine("prev_homing - cur_homing == 1");
                                    }

                                    if (printer.prev_delta_calib - cur_delta_calib == 1 && !printer.delta_calib_go_next_p)
                                    {
                                        Console.WriteLine("cur_delta_calib - prev_delta_calib == 1");
                                        if (printer.delta_calibr_counter == 0)
                                        {
                                            printer.offset_frame = printer.cur_frame;
                                        }


                                        printer.points_res_calibrate_abc[printer.delta_calibr_counter] = (long[])printer.cur_pos.Clone();
                                        printer.delta_calibr_counter++;
                                        Console.WriteLine("calibr_counter: " + printer.delta_calibr_counter + "/ " + printer.delta_calibr_counter_max);
                                        if (printer.delta_calibr_counter >= printer.delta_calibr_counter_max)
                                        {
                                            printer.delta_calibr_en = false;
                                            printer.delta_comp_prop_calibr();
                                            _TCPserver1.pushBuffer_in("num1 M589 X180" + "\n");
                                        }
                                        var delta_orig_commands = new List<string>();
                                        delta_orig_commands.Add("G1 X" + printer.cur_frame.p_xyz.x + " Y" + printer.cur_frame.p_xyz.y + " Z" + printer.cur_frame.p_xyz.z + " F1200");
                                        //delta_orig_commands.Add("G1 Z"+2*printer.points_for_calibrate_xy[printer.delta_calibr_counter].z);
                                        delta_orig_commands.Add("G1 Z" + printer.points_for_calibrate_xy[printer.delta_calibr_counter].z);
                                        delta_orig_commands.Add("G1 X" + printer.points_for_calibrate_xy[printer.delta_calibr_counter].x + " Y" + printer.points_for_calibrate_xy[printer.delta_calibr_counter].y);
                                        //prog_orig_commands g code to next point
                                        var frames_xyz_test = printer.convert_g_code_to_stepperframes(delta_orig_commands.ToArray(), printer);



                                        /*prog_commands = StepperFrame.convert_g_code(frames_xyz_test, ref printer, offset_frame).ToList();
                                        if (prog_commands != null)
                                        {
                                            prog_commands = StepperFrame.prepare_g_code_to_load(prog_commands.ToArray(), ref printer).ToList();
                                            max_count_cur_prog = prog_commands.Count;
                                            cur_prog_line = 0;
                                            prog_state = programm_state.MOVE;

                                            delta_calib_go_next_p = true;
                                            Console.WriteLine(delta_calib_go_next_p + " " + cur_ring_buf_en + " " + cur_prog_line + " ");
                                        }*/

                                    }

                                    /*if (prev_delta_calib - cur_delta_calib == 1 && !delta_calib_go_next_p)
                                    {
                                        var delta_orig_commands = new List<string>();
                                        delta_orig_commands.Add("G1 Z" + printer.points_for_calibrate_xy[printer.delta_calibr_counter].z + " F600");
                                        //prog_orig_commands g code to next point
                                        var frames_xyz = StepperFrame.convert_g_code_to_stepperframes(delta_orig_commands.ToArray(), printer);
                                        max_count_cur_prog = frames_xyz.Length;
                                        prog_commands = StepperFrame.convert_g_code(frames_xyz, printer, offset_frame).ToList();
                                        cur_prog_line = 0;
                                        prog_state = programm_state.MOVE;
                                        delta_calib_nozzle_up = false;

                                    }
                                    */
                                    if (printer.delta_calib_go_next_p && cur_ring_buf_en == 0) Console.WriteLine(printer.cur_prog_line + "/" + printer.max_count_cur_prog);


                                    if (printer.delta_calib_go_next_p && cur_ring_buf_en == 0 && printer.cur_prog_line > printer.max_count_cur_prog - 5)
                                    {
                                        Console.WriteLine(printer.delta_calib_go_next_p + " " + cur_ring_buf_en + " " + printer.cur_prog_line + " " + printer.max_count_cur_prog / 2);
                                        Console.WriteLine("delta_calib_go_next_p && cur_ring_buf_en == 0");
                                        _TCPserver1.pushBuffer_in("num1 M589 Y80" + "\n");
                                        printer.delta_calib_go_next_p = false;
                                    }

                                }

                                // (prev_delta_calib / prev_homing — только для дельты, не нужны)
                                // Console.WriteLine(mes);
                                printer.prev_pos = (long[])printer.cur_pos.Clone();


                                //nossle calib_handler-----------------------------------------------------------------
                                // мембранный принтер: калибровка высот сопел лазером (MembraneGateway.cs)
                                board2_check();
                                servo_queue_step();
                                membrane_calib_step(commands_load, printer_work);


                            }
                            //catch
                            {

                            }
                        }
                        // Console.WriteLine(commands1.Count);
                        if (commands1.Count > 0)
                        {

                            // var cur_num_board = (long)Convert.ToInt32(vars_from_mes[1]);
                            var cur_num_ins = commands1[0].num - count_send1;
                            //Console.WriteLine("send1 com pre: " + cur_num_board + "/" + cur_num_ins+" "+ count_send1 + " " + commands1[0].com);

                            if (!initing1)
                            {
                                initing1 = true;
                                count_send1 = commands1[0].num - cur_num_board - 1;
                                cur_num_ins = commands1[0].num - count_send1;
                                //Console.WriteLine("init 1 f:" + dtime + " " + (last_time_1 - start_time));
                                //Console.WriteLine("count_send1 " + count_send1 + ";cur_num_ins " + cur_num_ins + "; cur_num_board " + cur_num_board + "; commands1[0].num " + commands1[0].num);
                            }

                            if (cur_num_ins - 1 == cur_num_board)
                            {
                                var com_cur = "N" + cur_num_ins + " " + commands1[0].com;
                                var mes_out = Encoding.ASCII.GetBytes(com_cur);
                                udp_client1.Send(mes_out, mes_out.Length);

                                //Console.WriteLine("send1 com: " + cur_num_board + "/" + cur_num_ins + " " + com_cur+" "+mes);
                            }
                            else if (cur_num_ins == cur_num_board)
                            {
                                commands1.RemoveAt(0);

                                // count_send1++;
                                //Console.WriteLine("send1 else if: " + cur_num_board + "/" + cur_num_ins);
                            }
                            else
                            {

                                //Console.WriteLine("send1 else: " + cur_num_board + "/" + cur_num_ins);
                            }
                        }
                    }
                }

                if (udp_client2 != null)
                    if (udp_client2.Available > 0)
                    {


                        var res = udp_client2.Receive(ref udp_addres_2);
                        board2_seen();

                        long dtime = DateTime.Now.Ticks - last_time_2;
                        last_time_2 = DateTime.Now.Ticks;
                        if (dtime > 5000000)
                        {
                            initing2 = false;
                            Console.WriteLine("init 2 re:" + dtime + " " + (last_time_2 - start_time));
                        }
                        //Console.WriteLine(DateTime.Now.Ticks);

                        var mes = Encoding.ASCII.GetString(res) + "\n";
                        //Console.WriteLine("res2: " + mes);

                        if (res != null && !mes.Contains('M'))
                        {
                            var vars_from_mes = mes.Split(' ');
                            var cur_num_board = (long)Convert.ToInt32(vars_from_mes[1]);

                            //Console.WriteLine(vars_from_mes.Length);
                            if (vars_from_mes.Length >= 9)
                            {
                                //try
                                {

                                    var cur_send = (long)Convert.ToInt32(vars_from_mes[3]);
                                    if (vars_from_mes[4].Length == 5)
                                    {
                                        printer.all_steps2 = Convert.ToInt32(vars_from_mes[4][0]) - 48;
                                        // нагрев стола — на плате 2 (L): M190 ждёт её флаг
                                        printer.wait_term2 = Convert.ToInt32(vars_from_mes[4][4]) - 48;
                                        printer.wait_term = (printer.wait_term1 == 1 || printer.wait_term2 == 1) ? 1 : 0;
                                    }
                                    printer.ring_write_max2 = Convert.ToInt64(vars_from_mes[2]);
                                    membrane_board_state(2, vars_from_mes, cur_send);
                                    if (cur_send == 1 && vars_from_mes.Length >= 13)
                                    {
                                        var poses2 = new long[8];
                                        for (int i = 0; i < 8; i++) poses2[i] = Convert.ToInt64(vars_from_mes[5 + i]);
                                        printer.set_all_pos2(poses2);
                                    }
                                    

                                }
                                //catch
                                {

                                }
                            }
                            if (_TCPserver1.connected)
                            {
                                // хвост для пульта: стол A B (°), Z4 Z5 Z6, E4 E5 E6 (мм)
                                _TCPserver1.pushBuffer(mes.TrimEnd('\n', '\r', ' ') + " " + board2_tail() + "\n");
                            }

                            if (commands2.Count > 0 && !mes.Contains('M') && !mes.Contains('N'))
                            {

                                //var cur_num_board = (long)Convert.ToInt32(mes.Split(' ')[1]);
                                //Console.WriteLine("send1 com: " + cur_num_board + "/" + count_send1 + " " + coms1[0]);
                                var cur_num_ins = commands2[0].num - count_send2;
                                //Console.WriteLine("send2 com pre: " + cur_num_board + "/" + cur_num_ins + " " + count_send2 + " " + commands2[0].com);
                                if (!initing2)
                                {
                                    initing2 = true;
                                    count_send2 = commands2[0].num - cur_num_board - 1;
                                    cur_num_ins = commands2[0].num - count_send2;
                                    //Console.WriteLine("count_send1 " + count_send1 + ";cur_num_ins " + cur_num_ins + "; cur_num_board " + cur_num_board + "; commands1[0].num " + commands1[0].num);
                                    //Console.WriteLine("init 2 f:" + dtime + " " + (last_time_2 - start_time));
                                }

                                if (cur_num_ins - 1 == cur_num_board)
                                {
                                    var com_cur = "N" + cur_num_ins + " " + commands2[0].com;
                                    var mes_out = Encoding.ASCII.GetBytes(com_cur);
                                    udp_client2.Send(mes_out, mes_out.Length);

                                    //Console.WriteLine("send2 com: " + cur_num_board + "/" + cur_num_ins + " " + com_cur);
                                }
                                else if (cur_num_ins == cur_num_board)
                                {
                                    commands2.RemoveAt(0);

                                    // count_send1++;
                                    //Console.WriteLine("send1 else if: " + cur_num_board + "/" + cur_num_ins);
                                }
                                else
                                {

                                    //Console.WriteLine("send1 else: " + cur_num_board + "/" + cur_num_ins);
                                }
                            }

                        }
                    }


                //Console.
                // if (_TCPserver1.connected) _TCPserver1.handle();

                //if (com_num > 1) Console.WriteLine(com_num);

            }


        }


        public void load_settings()
        {
            var st = load_obj<SettingsString>("settings_printer.json");
            if (st == null)
            {
                Console.WriteLine("settings_printer.json не найден или повреждён — создаю с настройками по умолчанию");
                st = new SettingsString();
                st.motor_layout = SettingsString.MOTOR_LAYOUT_CUR;
            }
            st.fill_missing();
            //st.migrate_motor_layout();
            printer.settins_string = st;
            st.apply_planner_settings();

            // Обе платы по схеме: 0 X/стол, 1 Y/стол, 2 Z, 3 E, 4 Z, 5 E, 6 Z, 7 E (головки — head_z_motor / head_e_motor)
            for (int i = 0; i < st.motors_count1; i++)
            {
                _TCPserver1.pushBuffer_in("num1 M587" +
                    " I" + i +
                    " A" + Math.Round(st.a_max1[i], 3) +
                    " V" + Math.Round(st.v_def1[i], 3) +
                    " E" + st.end_inv1[i] +
                    " D" + st.motor_dir1[i] +
                    " R" + st.steps_per_mm1[i] +
                    " K" + st.home_dir1[i] +
                    "\n");
            }
            for (int i = 0; i < st.motors_count1; i++)
            {
                // Z — мягкие концевики мотора (soft_en1): при 1 ось не двигается, пока не прошла базирование
                _TCPserver1.pushBuffer_in("num1 M587" +
                    " I" + i +
                    " X" + st.soft_min_pos1[i] +
                    " Y" + st.soft_max_pos1[i] +
                    " Z" + (i < st.soft_en1.Length && st.soft_en1[i] != 0 ? 1 : 0) +
                    "\n");
            }
            foreach (var c in motor_current_commands(1)) _TCPserver1.pushBuffer_in(c + "\n");
            send_board2_settings();             // плата 2 (повторно — когда выйдет на связь)
            printer.table_vel = st.table_vel;
            printer.update_head_offsets();
            // маски кольцевых буферов по выбранным головкам
            _TCPserver1.pushBuffer_in("num1 M588 K" + printer.z_mask_of(1, printer.print_mask) + " L" + printer.e_mask_of(1, printer.print_mask) + "\n");
            // сервоприводы захвата шприцов (обе платы), уровень концевика штока, лазеры (плата 1)
            send_servo_settings();
            _TCPserver1.pushBuffer_in("num1 M589 J" + (st.syr_end_trig_level != 0 ? 1 : 0) + "\n");
            // уровень датчиков лазера при перекрытом луче (для поиска сопла при калибровке)
            _TCPserver1.pushBuffer_in("num1 M589 L" + (st.laser_blocked_level != 0 ? 1 : 0) + "\n");
            // фильтр лазеров при поиске сопла
            _TCPserver1.pushBuffer_in("num1 M589 F" + Math.Max(0, st.laser_filter_ms) + "\n");
            save_obj("settings_printer.json", st);
        }

        // Кадр «поднять Z шприца tool в парковку» (машинные мм, settings: z_park_mm)
        StepperFrame park_z_frame(int tool, bool wait)
        {
            var zm = printer.z_motor(tool);
            var z = printer.settins_string.z_park_mm[Math.Clamp(tool, 0, StepperPrinter.TOOLS_COUNT - 1)];
            return new StepperFrame(1, 587, "I" + zm + " P" + z.ToString(System.Globalization.CultureInfo.InvariantCulture), false, wait ? 1 : 0);
        }

        static string fmt_mm(double v)
        {
            return Math.Round(v, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static int val_from_command(string cmd)
        {
            var command_af = cmd.Replace("  ", " ");
            var vars = command_af.Trim().Split(' ');
            var var = Convert.ToInt32(vars[1]);
            return var;
        }
        static double val_from_command_d(string cmd)
        {
            var command_af = cmd.Replace("  ", " ");
            var vars = command_af.Trim().Split(' ');
            var var = Convert.ToDouble(vars[1]);
            return var;
        }

        static double[] vals_from_command_d(string cmd, int len)
        {
            var command_af = cmd.Replace("  ", " ");
            var vars = command_af.Trim().Split(' ');
            var vals = new double[len];
            for (int i = 0; i < len; i++)
            {
                vals[i] = Convert.ToDouble(vars[1 + i]);
            }

            return vals;
        }


        static int[] vals_from_command(string cmd, int len)
        {
            var command_af = cmd.Replace("  ", " ");
            var vars = command_af.Trim().Split(' ');
            var vals = new int[len];
            for (int i = 0; i < len; i++)
            {
                vals[i] = Convert.ToInt32(vars[1 + i]);
            }

            return vals;
        }
        // Режим MJPG по камерам: {ширина, высота}. Камера должна иметь такой режим MJPG
        // (у A4tech FHD: 1920x1080, 1280x720, 800x600, 640x480, 640x360, 320x240 — все 30 к/с).
        static int[,] cam_size = { { 1920, 1080 }, { 1920, 1080 }, { 640, 480 } };

        Thread start_cam(int ind, int port)
        {
            // Кадр JPEG от камеры уходит в UDP как есть: без распаковки и повторного сжатия.
            // Отдельный поток не нужен — кадры приходят из потока DirectShow (событие FrameReady).
            var cam = CameraMjpg.Open(ind, cam_size[ind, 0], cam_size[ind, 1], 30, out string err);
            if (cam == null)
            {
                Console.WriteLine("cam" + ind + ": камера не открылась: " + err);
                return null;
            }
            cam.SetExposure(-7);
            Console.WriteLine("cam" + ind + ": " + cam.Name + ", MJPG " + cam.Width + "x" + cam.Height + " " + cam.Fps + " fps");

            var udpSender = new UdpClient();
            udpSender.Client.SendBufferSize = 4 * 1024 * 1024;   // кадр FullHD уходит пачкой частей
            uint frame_id = 0;
            cam.FrameReady += (c, jpeg) =>
            {
                var client = _TCPserver1.get_client();
                if (client == null) return;
                try
                {
                    send_frame_udp(udpSender, new IPEndPoint(client.Address, ports_cam[ind]), jpeg, frame_id++);
                }
                catch (Exception e) { Console.WriteLine("cam" + ind + ": " + e.Message); }
            };
            _cameras[ind] = cam;
            _isStreaming[ind] = true;
            Console.WriteLine("Начало видеопотока через UDP...  " + ind);
            return null;
        }

        // Распакованные последние кадры камер — только по запросу (калибровка по изображению)
        Mat[] decode_last_frames()
        {
            var res = new Mat[_cameras.Length];
            for (int i = 0; i < _cameras.Length; i++)
                res[i] = _cameras[i]?.DecodeLast();
            return res;
        }

        public void auto_setup_cams()
        {
            var frms_st = decode_last_frames();
            CvInvoke.Imshow("st1", frms_st[1]);
            _TCPserver1.pushBuffer_in("M585 A R0\n");
            _TCPserver1.pushBuffer_in("M585 C R0\n");
            Thread.Sleep(500);
            _TCPserver1.pushBuffer_in("M585 A R255\n");
            Thread.Sleep(500);
            var frms_bef = decode_last_frames();
            CvInvoke.Imshow("bef1", frms_bef[1]);
            Thread.Sleep(500);
            _TCPserver1.pushBuffer_in("M585 A R0\n");
            Thread.Sleep(500);
            _TCPserver1.pushBuffer_in("M585 C R255\n");
            Thread.Sleep(500);
            _TCPserver1.pushBuffer_in("M585 C R0\n");
            var frms_aft = decode_last_frames();

            var delt_bef = comp_delt_mats(frms_st, frms_bef);
            var delt_aft = comp_delt_mats(frms_st, frms_aft);

            int maxIndex_bef = Array.IndexOf(delt_bef, delt_bef.Max());
            int maxIndex_aft = Array.IndexOf(delt_aft, delt_aft.Max());

            ports_cam[maxIndex_bef] = 5000;
            ports_cam[maxIndex_aft] = 5001;
            var vals_used = new bool[] { false, false, false };
            vals_used[maxIndex_bef] = true;
            vals_used[maxIndex_aft] = true;
            for (int i = 0; i < vals_used.Length; i++)
            {
                if (!vals_used[i])
                {
                    ports_cam[i] = 5002;
                }
            }
        }



        public static double[] comp_delt_mats(Mat[] frames_st, Mat[] frames_past)
        {
            var delts = new double[frames_st.Length];
            for (int i = 0; i < frames_st.Length; i++)
            {
                if (frames_past[i] != null && frames_st[i] != null)
                {
                    Mat delt_mat = frames_past[i] - frames_st[i];
                    CvInvoke.CvtColor(delt_mat, delt_mat, ColorConversion.Rgb2Gray);
                    delts[i] = delt_mat.ToImage<Gray, byte>().GetAverage().Intensity;
                }

            }
            return delts;
        }
        const int FRAG_PAYLOAD = 60000;   // одна машина (127.0.0.1); по сети лучше 1400 — без IP-фрагментации
        static void send_frame_udp(UdpClient udp, IPEndPoint ep, byte[] jpeg, uint frame_id)
        {
            int count = (jpeg.Length + FRAG_PAYLOAD - 1) / FRAG_PAYLOAD;
            if (count > ushort.MaxValue) return;
            byte[] pkt = new byte[12 + FRAG_PAYLOAD];
            pkt[0] = (byte)'B'; pkt[1] = (byte)'P'; pkt[2] = (byte)'F'; pkt[3] = (byte)'1';
            pkt[4] = (byte)(frame_id >> 24); pkt[5] = (byte)(frame_id >> 16);
            pkt[6] = (byte)(frame_id >> 8); pkt[7] = (byte)frame_id;
            pkt[10] = (byte)(count >> 8); pkt[11] = (byte)count;
            for (int i = 0; i < count; i++)
            {
                int off = i * FRAG_PAYLOAD;
                int len = Math.Min(FRAG_PAYLOAD, jpeg.Length - off);
                pkt[8] = (byte)(i >> 8); pkt[9] = (byte)i;
                Buffer.BlockCopy(jpeg, off, pkt, 12, len);
                udp.Send(pkt, 12 + len, ep);
            }
        }

        static byte[] FrameToJpegBytesEmgu(Mat frame, int quality = 70)
        {
            KeyValuePair<ImwriteFlags, int>[] encodeParams = new KeyValuePair<ImwriteFlags, int>[]
            {
            new KeyValuePair<ImwriteFlags, int>(ImwriteFlags.JpegQuality, quality)
            };
            byte[] buffer;
            using (VectorOfByte vector = new VectorOfByte())
            {
                CvInvoke.Imencode(".jpg", frame, vector, encodeParams);
                buffer = vector.ToArray();
            }
            return buffer;

        }

        static public void save_obj(string path, object obj)
        {
            JsonSerializer serializer = new JsonSerializer();
            serializer.NullValueHandling = NullValueHandling.Ignore;
            serializer.Formatting = Newtonsoft.Json.Formatting.Indented;
            using (StreamWriter sw = new StreamWriter(path))
            using (JsonWriter writer = new JsonTextWriter(sw))
            {
                serializer.Serialize(writer, obj);
            }
        }
        static public T load_obj<T>(string path, string text = null)
        {
            string jsontext = "";

            try
            {
                if (text != null)
                {
                    jsontext = text;
                }
                else
                {
                    using (StreamReader file = File.OpenText(path))
                    {
                        jsontext = file.ReadToEnd();
                    }
                    // Console.WriteLine(path + "__________________________");
                    //Console.WriteLine(jsontext);
                }
                return JsonConvert.DeserializeObject<T>(jsontext);
            }
            catch
            {
                return default(T);
            }

        }

    }


    class Command
    {

        public long num;
        public string com;
        public Command(long num, string com)
        {
            this.com = com;
            this.num = num;
        }

    }

    public class SettingsString
    {
        //планировщик
        public double max_acs;
        public double max_r;
        // люфт ремней X/Y, мм: выборка при смене направления оси в программах (0 — выкл.)
        public double backlash_x;
        public double backlash_y;
        public double min_dist;

        //настройки моторов
        public int motors_count1 = 8;

        // Fabion: порядок моторов в массивах *1 (индекс = номер мотора на Octopus).
        // 0 (нет в файле) — старый: X Y Z1 Z2 Z3 E1 E2 E3; 2 — текущий: X Y Z1 E1 Z2 E2 Z3 E3
        public const int MOTOR_LAYOUT_CUR = 2;
        public int motor_layout = 0;

        public double[] a_max1;
        public double[] v_def1;
        public int[] end_inv1;
        public int[] motor_dir1;
        public int[] steps_per_mm1;
        public int[] home_dir1;
        public int[] home_pos1;
        public int[] soft_max_pos1;
        public int[] soft_min_pos1;

        public int motors_count2 = 8;   // мембранный принтер: плата 2 — два мотора стола, Z и E головок 1–3

        // высота парковки Z1..Z6 (машинные мм) — куда поднимается невыбранная головка
        public double[] z_park_mm;

        //---------------- мембранный принтер: головки ----------------
        // моторы Z и E головок 1..6 на их платах (головки 1–3 — плата 2, 4–6 — плата 1; по схеме Z 2/4/6, E 3/5/7)
        public int[] head_z_motor;
        public int[] head_e_motor;
        // где сопло головки относительно сопла головки 1 на каретке (X, Y), мм
        public double[] head_pitch_x;
        public double[] head_pitch_y;
        // калибровка лазером: машинная Z, при которой сопло перекрывает луч; ok — значение есть
        public double[] nozzle_z_hit;
        public bool[] nozzle_hit_ok;
        // высоты головок, выставленные вручную («Установить 0 здесь»): машинная Z; ok — значение есть.
        // Действуют при печати в ручной СК (M641 0)
        public double[] z_manual;
        public bool[] z_manual_ok;
        public double calib_vel = 1.0;          // скорость поиска луча, мм/с (головки 4–6, плата 1 с лазером)
        public double calib_vel_board2 = 0.3;   // головки 1–3: плату 2 останавливает шлюз по сети — медленнее
        // калибровка: Z без поиска луча (подъёмы, опускание между проходами змейки), мм/с;
        // не быстрее скорости ручного перемещения. С поиском — calib_vel / calib_vel_board2
        public double calib_z_move_vel = 10.0;
        // калибровка (луч один, вдоль X): сначала сопло ищется по Y — «змейка»: проход по Y поперёк луча
        // от номинала −calib_y_span до +calib_y_span, после каждого прохода без перекрытия Z вниз на
        // calib_z_step; затем края по Y с двух сторон (ось = середина); затем Z над осью.
        // calib_y_span — на сколько отходить от номинальной Y в каждую сторону, мм (0 — без поиска по Y, только Z)
        public double calib_y_span = 3.0;
        // вход лазера калибровки на плате 1: 0 — LASER_END1 (PB6), поиск флагом C; 1 — LASER_END2 (PB7), флагом A
        // (в прошивке Fabion это «луч X»). Останавливают каретку оба одинаково — меняется только вход.
        public int calib_laser = 0;
        public double calib_z_step = 0.5;       // шаг опускания между проходами змейки, мм
        public double calib_y_sweep_vel = 4.0;  // скорость прохода змейки, мм/с
        public double calib_y_depth = 0.3;      // после находки ещё ниже, мм — чтобы луч пересекал тело сопла
        public double calib_y_vel = 1.0;        // скорость точного поиска краёв по Y, мм/с
        public double calib_z_clear = 0.5;      // запас над последним проходом без перекрытия — откуда точный поиск Z
        public double[] nozzle_y_axis;          // результат: машинная Y оси сопла на луче (для контроля)
        // расстояние «луч → стол» каждой головки: машинная Z касания стола минус nozzle_z_hit (M656)
        public double[] table_dz;
        public bool[] table_dz_ok;
        public double table_vel = 20;           // стол: скорость, мм/с (оба мотора стола)
        // стол (плата 2, моторы 0 и 1 вместе): положения «рабочее» и «убран», мм от концевиков
        public double table_work_mm = 0;
        public double table_away_mm = 0;
        // мягкие концевики платы 2 по моторам: 1 — ось не двигается, пока не прошла базирование
        public int[] soft_en2 = { 0, 0, 0, 0, 0, 0, 0, 0 };
        // пауза между командами сервоприводам, мс (SG90 тянут ток при старте — двигаем по одному)
        public int servo_gap_ms = 400;
        // ток драйверов TMC2209, мА (RMS), моторы 0..7 каждой платы; 0 — не менять (в прошивке 400).
        // Шлюз отправляет M906 при загрузке настроек и когда плата 2 выходит на связь (EEPROM в прошивке нет)
        public int[] motor_current1 = new int[8];
        public int[] motor_current2 = new int[8];
        // серво прижима поворотного стола (плата 2, серво 3 и 4), тики по 10 мкс (150 = 1,5 мс — середина)
        public int[] table_clamp_close_pos = { 150, 150 };
        public int[] table_clamp_open_pos = { 150, 150 };

        public double[] a_max2;
        public double[] v_def2;
        public int[] end_inv2;
        public int[] motor_dir2;
        public int[] steps_per_mm2;
        public int[] home_dir2;
        public int[] home_pos2;
        public int[] soft_max_pos2;
        public int[] soft_min_pos2;
        //------------------------------------------
        public int[] take_left_manip_rot;
        public int[] take_left_manip_vert;

        public double[] take_left_manip_x;
        public double[] take_left_manip_y;
        public double[] take_left_manip_z;

        //------------------------------------------
        public int[] take_right_manip_rot;
        public int[] take_right_manip_vert;

        public double[] take_right_manip_x;
        public double[] take_right_manip_y;
        public double[] take_right_manip_z;


        //------------------------------------------

        public double[] calibrate_nossle_x;
        public double[] calibrate_nossle_y;
        public double[] calibrate_nossle_z;

        // скорости лазерной калибровки, мм/с: переезды между точками и медленный проход через луч
        public double laser_calibr_vel_fast = 10;
        public double laser_calibr_vel_slow = 3;
        // фильтр лазеров на плате, мс: луч «перекрыт», только если перекрыт почти непрерывно (~90 %) это время;
        // более короткие ложные срабатывания не видны ни калибровке, ни на экране (0 — без фильтра)
        public int laser_filter_ms = 30;
        // проверки калибровки: макс. расстояние между краями луча по X/Y (мм), допуск двух касаний по Z (мм),
        // высота подъёма для повторного касания по Z (мм), число повторов при неудаче
        public double laser_calibr_max_width = 3;
        public double laser_calibr_z_tol = 0.2;
        public double laser_calibr_z_recheck = 2;
        public int laser_calibr_retries = 3;
        // смещение головы каждого шприца относительно точек калибровки (мм): [шприц 1, шприц 2, шприц 3]
        public double[] calibrate_nossles_offset_x;
        public double[] calibrate_nossles_offset_y;
        public double[] calibrate_nossles_offset_z;
        //------------------------------------------

        public double[] offset_plate_x;
        public double[] offset_plate_y;
        public double[] offset_plate_z;

        public double offset_las_sys_x = 0;
        public double offset_las_sys_y = 0;
        public double offset_las_sys_z = 0;



        //------------------------------------------

        public int table_work_pos = 0;
        public int table_change_pos = 0;
        public int table_open_pos = 0;
        public int lift_up_val = 0;

        // Fabion: мягкие концевики по моторам (0 X, 1 Y, 2 Z1, 3 E1, 4 Z2, 5 E2, 6 Z3, 7 E3): 1 — включены
        public int[] soft_en1 = { 0, 0, 0, 0, 0, 0, 0, 0 };
        // серво захвата шприцов головок 1..6, тики по 10 мкс (115 ≈ 1,15 мс)
        public int[] servo_close_pos = { 136, 136, 136, 136, 136, 136 };
        public int[] servo_open_pos = { 115, 115, 115, 115, 115, 115 };
        // Fabion: уровень концевика штока шприца (SYR_END) при срабатывании
        public int syr_end_trig_level = 1;
        public int servo_open_val = 0;
        public int servo_close_val = 0;

        public int servo_osc1_open_val = 0;
        public int servo_osc1_close_val = 0;

        public int servo_osc2_open_val = 0;
        public int servo_osc2_close_val = 0;

        public int osc_rot_start_pos1 = 0;
        public int osc_rot_start_pos2 = 0;
        // Fabion: уровень сигнала датчика лазера, когда луч перекрыт (датчики Fabion: 1)
        public int laser_blocked_level = 1;



        public SettingsString()
        {
            a_max1 = new double[motors_count1];
            v_def1 = new double[motors_count1];
            end_inv1 = new int[motors_count1];
            motor_dir1 = new int[motors_count1];
            steps_per_mm1 = new int[motors_count1];
            home_dir1 = new int[motors_count1];
            home_pos1 = new int[motors_count1];

            a_max2 = new double[motors_count2];
            v_def2 = new double[motors_count2];
            end_inv2 = new int[motors_count2];
            motor_dir2 = new int[motors_count2];
            steps_per_mm2 = new int[motors_count2];
            home_dir2 = new int[motors_count2];
            home_pos2 = new int[motors_count2];

            for (int i = 0; i < motors_count1; i++)
            {
                a_max1[i] = 2;
                v_def1[i] = 2;
                end_inv1[i] = 0;
                motor_dir1[i] = 1;
                steps_per_mm1[i] = 100;
                home_dir1[i] = 1;
                home_pos1[i] = 0;
            }

            for (int i = 0; i < motors_count2; i++)
            {
                a_max2[i] = 2;
                v_def2[i] = 2;
                end_inv2[i] = 0;
                motor_dir2[i] = 1;
                steps_per_mm2[i] = 100;
                home_dir2[i] = 1;
                home_pos2[i] = 0;
            }
        }

        // Fabion: заполнить отсутствующие в json поля значениями по умолчанию
        // Fabion: переставить настройки моторов из старого порядка (X Y Z1 Z2 Z3 E1 E2 E3)
        // в новый (X Y Z1 E1 Z2 E2 Z3 E3), чтобы настройки Z и E остались за своими осями
        public void migrate_motor_layout()
        {
            if (motor_layout >= MOTOR_LAYOUT_CUR) return;
            int[] from = { 0, 1, 2, 5, 3, 6, 4, 7 };   // новый мотор i берёт настройки старого from[i]
            T[] P<T>(T[] a) { if (a == null || a.Length < 8) return a; var r = (T[])a.Clone(); for (int i = 0; i < 8; i++) r[i] = a[from[i]]; return r; }
            a_max1 = P(a_max1); v_def1 = P(v_def1);
            end_inv1 = P(end_inv1); motor_dir1 = P(motor_dir1); steps_per_mm1 = P(steps_per_mm1);
            home_dir1 = P(home_dir1); home_pos1 = P(home_pos1);
            soft_min_pos1 = P(soft_min_pos1); soft_max_pos1 = P(soft_max_pos1);
            motor_layout = MOTOR_LAYOUT_CUR;
            Console.WriteLine("settings_printer.json: настройки моторов переставлены в порядок X Y Z1 E1 Z2 E2 Z3 E3");
        }

        public void fill_missing()
        {
            int n = motors_count1;
            double[] D(double[] a, double v) { if (a != null && a.Length >= n) return a; var r = new double[n]; for (int i = 0; i < n; i++) r[i] = (a != null && i < a.Length) ? a[i] : v; return r; }
            int[] I(int[] a, int v) { if (a != null && a.Length >= n) return a; var r = new int[n]; for (int i = 0; i < n; i++) r[i] = (a != null && i < a.Length) ? a[i] : v; return r; }
            a_max1 = D(a_max1, 2); v_def1 = D(v_def1, 2);
            end_inv1 = I(end_inv1, 0); motor_dir1 = I(motor_dir1, 1); steps_per_mm1 = I(steps_per_mm1, 100);
            home_dir1 = I(home_dir1, 1); home_pos1 = I(home_pos1, 0);
            soft_min_pos1 = I(soft_min_pos1, 0); soft_max_pos1 = I(soft_max_pos1, 100000);
            // плата 2 (в файлах Fabion motors_count2 = 0)
            if (motors_count2 < 8) motors_count2 = 8;
            int n2 = motors_count2;
            double[] D2(double[] a, double v) { if (a != null && a.Length >= n2) return a; var r = new double[n2]; for (int i = 0; i < n2; i++) r[i] = (a != null && i < a.Length) ? a[i] : v; return r; }
            int[] I2(int[] a, int v) { if (a != null && a.Length >= n2) return a; var r = new int[n2]; for (int i = 0; i < n2; i++) r[i] = (a != null && i < a.Length) ? a[i] : v; return r; }
            a_max2 = D2(a_max2, 2); v_def2 = D2(v_def2, 2);
            end_inv2 = I2(end_inv2, 0); motor_dir2 = I2(motor_dir2, 1); steps_per_mm2 = I2(steps_per_mm2, 100);
            home_dir2 = I2(home_dir2, 1); home_pos2 = I2(home_pos2, 0);
            soft_min_pos2 = I2(soft_min_pos2, 0); soft_max_pos2 = I2(soft_max_pos2, 100000);
            // головки 1..6
            const int H = 6;
            double[] DH(double[] a, double v) { if (a != null && a.Length >= H) return a; var r = new double[H]; for (int i = 0; i < H; i++) r[i] = (a != null && i < a.Length) ? a[i] : v; return r; }
            int[] IH(int[] a, Func<int, int> v) { if (a != null && a.Length >= H) return a; var r = new int[H]; for (int i = 0; i < H; i++) r[i] = (a != null && i < a.Length) ? a[i] : v(i); return r; }
            // старая раскладка пульта/шлюза от 2 декабря (Z 2,3,4 / E 5,6,7) — по схеме Z 2,4,6 / E 3,5,7
            if (head_z_motor != null && head_e_motor != null &&
                string.Join(",", head_z_motor) == "2,3,4,2,3,4" && string.Join(",", head_e_motor) == "5,6,7,5,6,7")
            {
                head_z_motor = null; head_e_motor = null;
                Console.WriteLine("settings_printer.json: моторы головок переставлены по схеме: Z 2,4,6, E 3,5,7");
            }
            head_z_motor = IH(head_z_motor, i => 2 + 2 * (i % 3));
            head_e_motor = IH(head_e_motor, i => 3 + 2 * (i % 3));
            servo_close_pos = IH(servo_close_pos, i => 136);
            servo_open_pos = IH(servo_open_pos, i => 115);
            if (soft_en1 == null || soft_en1.Length < 8) soft_en1 = I(soft_en1, 0);
            if (soft_en2 == null || soft_en2.Length < 8) soft_en2 = I2(soft_en2, 0);
            if (servo_gap_ms < 0) servo_gap_ms = 0;
            int[] I8(int[] a) { var r = new int[8]; for (int i = 0; i < 8; i++) r[i] = (a != null && i < a.Length) ? Math.Max(0, Math.Min(2000, a[i])) : 0; return r; }
            motor_current1 = I8(motor_current1);
            motor_current2 = I8(motor_current2);
            if (table_clamp_close_pos == null || table_clamp_close_pos.Length < 2) table_clamp_close_pos = new[] { 150, 150 };
            if (table_clamp_open_pos == null || table_clamp_open_pos.Length < 2) table_clamp_open_pos = new[] { 150, 150 };
            // парковка, если не задана: на 2 мм ниже программного максимума Z (Z базируется вверх)
            int park_given = z_park_mm == null ? 0 : z_park_mm.Length;
            z_park_mm = DH(z_park_mm, 0);
            for (int h = park_given; h < H; h++)
            {
                int zm = head_z_motor[h];
                var smax = StepperPrinter.head_board(h) == 1 ? soft_max_pos1 : soft_max_pos2;
                var spm = StepperPrinter.head_board(h) == 1 ? steps_per_mm1 : steps_per_mm2;
                if (zm >= 0 && zm < smax.Length && zm < spm.Length && spm[zm] > 0)
                    z_park_mm[h] = Math.Max(0, (double)smax[zm] / spm[zm] - 2);
            }
            head_pitch_x = DH(head_pitch_x, 0);
            head_pitch_y = DH(head_pitch_y, 0);
            nozzle_z_hit = DH(nozzle_z_hit, 0);
            if (nozzle_hit_ok == null || nozzle_hit_ok.Length < H)
            {
                var r = new bool[H];
                for (int i = 0; i < H; i++) r[i] = nozzle_hit_ok != null && i < nozzle_hit_ok.Length && nozzle_hit_ok[i];
                nozzle_hit_ok = r;
            }
            z_manual = DH(z_manual, 0);
            if (z_manual_ok == null || z_manual_ok.Length < H)
            {
                var r = new bool[H];
                for (int i = 0; i < H; i++) r[i] = z_manual_ok != null && i < z_manual_ok.Length && z_manual_ok[i];
                z_manual_ok = r;
            }
            nozzle_y_axis = DH(nozzle_y_axis, 0);
            table_dz = DH(table_dz, 0);
            if (table_dz_ok == null || table_dz_ok.Length < H)
            {
                var r = new bool[H];
                for (int i = 0; i < H; i++) r[i] = table_dz_ok != null && i < table_dz_ok.Length && table_dz_ok[i];
                table_dz_ok = r;
            }
            if (calib_y_span < 0) calib_y_span = 0;
            if (calib_y_depth < 0) calib_y_depth = 0.3;
            if (calib_z_step <= 0) calib_z_step = 0.5;
            if (calib_y_sweep_vel <= 0) calib_y_sweep_vel = 4.0;
            if (calib_y_vel <= 0) calib_y_vel = 1.0;
            if (calib_z_clear <= 0) calib_z_clear = 0.5;
            if (calib_vel <= 0) calib_vel = 1.0;
            if (calib_z_move_vel <= 0) calib_z_move_vel = 10.0;
            if (calib_vel_board2 <= 0) calib_vel_board2 = 0.3;
            if (table_vel <= 0) table_vel = 20;
            if (calibrate_nossle_x == null || calibrate_nossle_x.Length < 3) calibrate_nossle_x = new double[] { 0, 0, 0 };
            if (calibrate_nossle_y == null || calibrate_nossle_y.Length < 3) calibrate_nossle_y = new double[] { 0, 0, 0 };
            if (calibrate_nossle_z == null || calibrate_nossle_z.Length < 3) calibrate_nossle_z = new double[] { 0, 0, 0 };
            if (calibrate_nossles_offset_x == null || calibrate_nossles_offset_x.Length < 3) calibrate_nossles_offset_x = new double[] { 0, 0, 0 };
            if (calibrate_nossles_offset_y == null || calibrate_nossles_offset_y.Length < 3) calibrate_nossles_offset_y = new double[] { 0, 0, 0 };
            if (calibrate_nossles_offset_z == null || calibrate_nossles_offset_z.Length < 3) calibrate_nossles_offset_z = new double[] { 0, 0, 0 };
            if (offset_plate_x == null || offset_plate_x.Length < 4) offset_plate_x = new double[] { 0, 0, 0, 0 };
            if (offset_plate_y == null || offset_plate_y.Length < 4) offset_plate_y = new double[] { 0, 0, 0, 0 };
            if (offset_plate_z == null || offset_plate_z.Length < 4) offset_plate_z = new double[] { 0, 0, 0, 0 };
            if (max_acs <= 0) max_acs = 50;
            if (max_r <= 0) max_r = 0.3;
            if (min_dist <= 0) min_dist = 0.1;
        }

        public void apply_planner_settings()
        {
            StepperPrinter.min_dist = min_dist;
            StepperPrinter.printer_max_r = max_r;
            StepperPrinter.printer_max_acs = max_acs;
            StepperPrinter.backlash_x = Math.Max(0, Math.Min(backlash_x, 3));
            StepperPrinter.backlash_y = Math.Max(0, Math.Min(backlash_y, 3));
        }

    }


}