using FluentAssertions;
using ImmichMCP.Services.Cleanup;
using Xunit.Abstractions;

namespace ImmichMCP.Tests.Services;

/// <summary>
/// ThumbHashes generated with the reference JavaScript encoder (thumbhash@0.1.1) from synthetic
/// scenes: three shots of the same beach scene (subject shifted a few percent, exposure +/-5%,
/// sensor noise), the same scene in portrait orientation, and two unrelated scenes.
/// </summary>
internal static class ThumbHashSamples
{
    public const string BeachA = "KNcJZYyoZol0h3h/hlmYgnhwiQWH";
    public const string BeachB = "KtcJbYyodnl0h3h/lliYgXdwiQWH";
    public const string BeachC = "JucFZYyoZ4h0h3h/hlmYgnhwiQWH";
    public const string BeachPortrait = "KNcJZQyoZnSH+GdYmIKot3hwiQWH";
    public const string Room = "jygGHYJCPKh2uIWJVwmbpCB3CGGI";
    public const string Forest = "1rgRJYSIeXd/d4h+d8h3eolwA2bp";
}

public class ThumbHashTests(ITestOutputHelper output)
{
    // hash, width, height, RGBA produced by the reference thumbHashToRGBA
    public static TheoryData<string, int, int, string> ReferenceRenderings => new()
    {
        { "KNcJZYyoZol0h3h/hlmYgnhwiQWH", 32, 23, "Rab7/0Oj+P9An/T/PZnv/zqU6v85j+b/Oo3j/zyL4v9Ai+L/RYzj/0mM5P9Li+P/TIni/0uG3/9Jgtv/Rn/Y/0N81f9BetP/P3rT/z571P8+ftb/PoLa/z6F3f8/ieH/Po3k/z6Q5/89lOr/PZbs/z2Z7v88m/D/PJ3y/zyd8v9Kqv//SKj8/0aj+P9DnvP/QJnv/0CV6/9Bkun/RJHo/0iS6f9Mkur/UJLq/1OS6v9TkOj/Uo3l/1CJ4v9Nhd7/SoLb/0iA2f9GgNn/RYLa/0aF3f9GiOD/Rozk/0aQ6P9GlOv/Rpfu/0Wa8f9EnfP/RJ/1/0Oh9/9Do/j/Q6P4/1Kx//9Rrv//T6v//0ym+/9Lovf/S570/0yc8v9QnPL/VJzz/1md9P9dnfX/X531/2Ca8/9fl/D/XJPs/1mP6P9WjOX/VIvj/1KL4/9SjeX/UpDo/1OU7P9UmPD/VJz0/1Sg9/9To/r/Uqb8/1Go/v9Qqv//T6z//0+t//9Prf//XLf//1q1//9Zsv//V67//1ar//9XqP3/Wqf8/16n/f9jqP7/Z6n//2up//9uqP//bqb+/2yi+v9pnvb/Zpry/2OX7/9hle3/YJbu/2CY8P9gnPP/YqD4/2Ol/P9jqf//Y63//2Kw//9hsv//X7T//162//9ctv//XLf//1u3//9iuv//Yrn//2C2//9gs///YLD//2Kv//9lr///arD//2+x//90sv//eLL//3qx//96rv//d6r//3Sl/P9woPj/bZ30/2uc8/9qnfT/ap/3/2yk+/9uqf//b67//3Cz//9wt///b7r//227//9rvf//ab3//2e+//9lvv//Zb7//2S4//9kt///ZLX//2Sy//9lsf//Z7D//2yx//9xsv//d7T//3y1//9/tf//gLP//3+w//98q///eKX6/3Sg9f9wnfL/bpvx/26c8v9voPX/caX6/3Oq//91sP//drX//3a6//91vP//c77//3C+//9tvv//a77//2m+//9ovv//Ya/7/2Gu+v9hrfn/Yqv4/2Sr9/9nq/j/bKz6/3Ku/P94sP//fLH//3+w//+Arv7/fqn6/3qj9f91ne//cJfp/2yT5f9pkuT/aZPm/2uX6f9tne//caP2/3Oq/P91sP//dbT//3S3//9yuP//brj//2u3//9otv//Zbb//2S1//9Zoej/WaDn/1qf5/9bn+b/Xp7m/2Kf6P9noer/baPt/3Ol7/93pvD/eaTw/3mh7f92m+f/cZTh/2qM2v9lhtT/YILP/12Azv9dgtD/X4bU/2OM2/9nlOL/apvp/22i8P9tpvT/bKn3/2mq+P9mqvf/Yqn2/16n9P9bpvP/WqXy/1CR0f9QkND/UY/Q/1KP0P9Vj9D/WpDS/1+S1P9llNf/apbZ/26W2v9vlNn/bo/V/2qIzv9jgMf/XHe+/1Vwt/9Qa7P/TWmx/01rs/9QcLj/VHfA/1mAyP9diND/YI/X/2GU3P9gl9//XZjg/1mY3/9Vlt7/UZTc/06T2v9Mktn/SIG5/0mBuf9JgLj/S4C4/06Buf9Tgrv/WIS9/16FwP9ih8L/ZYbC/2aDv/9jfbr/XnWz/1Zrqv9OYqH/RlqZ/0BUlP89UpL/PVSV/0BZmv9FYaL/Smus/1B0tf9TfL3/VYHC/1SFxv9Shsf/ToXG/0mExP9FgsL/QYDA/z9/v/9HeKT/R3ek/0h3pP9JdqT/THak/1F3pv9Weaj/W3qq/197rP9heqv/YXao/11vov9WZpr/TluQ/0RRhv88SH7/NUJ4/zI/dv8yQXn/NUd//ztQh/9BWpL/R2Sc/0xspP9Oc6v/Tnev/0t4sP9IeK//Q3au/z50q/87cqn/OXGo/052lv9OdZb/TnWV/1B0lf9SdJb/VnWX/1t2mf9fd5r/Y3eb/2V1mv9jcJb/X2mQ/1dfh/9OU3z/REhy/zo+af80OGP/MDZh/zA4Y/80Pmr/Okdz/0FRfv9HXIn/TWaS/09tmv9QcZ7/TnOg/0pzoP9GcZ7/QW+c/z5tmv88bJn/Xn6Q/159j/9ffI//YHuO/2J6jv9leo//aXuQ/218kf9we5L/cXmQ/3B0jP9rbIX/Y2F8/1lWcf9OSmb/REBd/z05V/85N1X/OTlX/z0/Xv9DSGj/S1Nz/1Jff/9YaYn/W3GR/1x2lv9beJj/V3iY/1N3l/9PdZX/S3OT/0lykv93jZD/d42Q/3eLj/94io7/eYmN/3yIjf9/iI7/g4mP/4aIkP+HhY7/hYCK/4B4g/94bnr/bmJv/2NWZP9ZTFr/UkVU/05CUv9ORFX/UUtc/1hUZv9fYHH/Z2t9/212iP9xfpD/coSW/3GGmf9uh5n/aoaY/2aElv9igpX/YYGU/5ajlv+VopX/laCT/5Wekv+WnJH/mJyQ/5ubkf+fm5L/opuS/6OYkf+hlI3/nIyH/5WCfv+Ld3P/gGtp/3ZhYP9vWln/a1dX/2pZWv9uX2D/dGhq/3x0dv+Df4L/iYqN/46Tlv+PmJz/jpuf/4ucoP+Im5//hJqd/4GYnP9/l5v/tbqc/7W5m/+0t5n/tLSX/7Sylf+2sZX/ubCV/7ywlv/AsJf/wa6W/8Cqk/+8o47/tZqG/6yPfP+ihHL/mHpp/5FzY/+McGH/jHJj/494af+UgXP/m4x+/6OXiv+poZX/raqe/66wpP+us6f/q7So/6ezqP+ksqb/obGl/5+wpP/Tz6D/0s2f/9HLnf/QyJr/0MWY/9HEmP/Uw5j/2MSZ/9vEm//ew5v/3sCZ/9u6lP/Vso3/zaiE/8Ode/+6lHP/so1t/66Ka/+ti23/r5By/7SZe/+6o4b/wa6R/8a4nP/KwKT/zMaq/8vJrv/Iyq//xcmu/8HIrf++x6z/vMar/+reoP/p3Z//59qc/+bXmf/m1Jf/59KW/+rSl//u0pn/8tOa//bTnP/30Zv/9c2Y//DGkv/pvYr/4LOC/9eqev/QpHT/y6By/8mhc//LpXj/z62B/9S2i//awJX/38mf/+LRp//j1qz/4tmv/9/asP/c2rD/2Niv/9XXrv/U1q3/+eeb//jlmf/24pb/9d+T//Tckf/12pD/+dqR//3bk///3Zb//96Y///dmf//2pf//9SS///MjP/3xIT/7rt9/+e1d//isXX/4LF2/+C0ev/ju4H/6MOK/+zMlP/w1Jz/8tuk//Pgqf/x46v/7+Os/+vjrP/n4av/5OCq/+Pfqf//6pH//+iP//7ljP/84Yn//N6H//3chv//3If//96J///gjf//4pD//+OS///hkv//3I///9aJ///Og//+xnz/9792//G7c//uunT/7r13//DCff/zyoX/99KN//rZlf/735z/++Og//nlo//25qP/8uWj/+7kof/r4qD/6uKg///ohv//5oT//+OB///fff/+23v//9p6///ae///3H7//9+D///ih///5Ir//+OL///gif//2oT//9N+///LeP//xHL/+sBv//e/b//2wXH/98V3//nLfv/80oX//tmM//7ekv/94pb/++OY//jjmP/04pf/8OGW/+3glf/r35T//+V8///jev//33b//ttz//3YcP/+1nD//9dx///Zdf//3Xr//+B////jgv//44T//+CC///bf///1Hn//81z///Gbf//wmr/+8Bp//nBa//5xXD/+8p2//3Rff/+1oP//tuI//3ejP/64I7/9t+O//Lejf/u3Yv/69uK/+nbif//43b//+B0///dcf/92W3//NVq//3Uav//1Gv//9dv///bdP//33r//+J+///if///4H///9t7///Udv//zXD//8Zq///CZ//8wGb/+sFo//rEbP/7yXL//M94//3Vfv/92YP//NyG//ndiP/13Yj/8NuH/+zahf/p2IT/6NiD/w==" },
        { "KNcJZQyoZnSH+GdYmIKot3hwiQWH", 23, 32, "UbL//1Oy//9Wsv//WbL//12w//9frf//YKn//1+j+/9dnPX/W5bv/1iS6/9XkOn/V5Dp/1eT7P9ZmPD/W572/1yl/P9cqv//XK///1qz//9Ytf//Vrb//1W2//9Nrf//T67//1Ku//9Vrv//Waz//1up//9cpfz/XJ/3/1qZ8f9Yk+v/VY7n/1SM5f9TjOX/VI/o/1WU7P9XmvL/WKD4/1im/f9Xq///Vq7//1Sw//9Ssf//UbL//0al+v9Ipvv/S6b7/0+m/P9Tpfv/VqP5/1ef9v9XmfH/VZPr/1ON5v9RieL/T4bf/0+H4P9PieL/UI7m/1GU7P9SmvH/Up/2/1Gk+v9Pp/z/Taj+/0up//9Kqv//P53y/0Ge8v9Fn/P/SZ/0/06f9P9RnfP/U5nw/1OU6/9Rjub/T4jh/02E3f9Lgdr/S4La/0uE3f9MiOH/TY7m/02T6/9NmO//S53z/0mf9f9Hofb/RaL3/0Oi9/88mOz/Ppnt/0Ka7v9Hm/D/TJvw/1CZ7/9Slu3/U5Lp/1GM5P9Ph9//TYLb/0uA2P9KgNj/SoLa/0uG3v9Li+P/TJDn/0uV7P9Jme//R5vx/0Sd8v9CnfL/QJ3y/z2X6v9AmOv/RJrt/0qb7/9PnPD/VJvw/1eZ7v9XlOv/V4/m/1WK4f9Thd3/UYPb/0+C2v9PhNz/T4jg/1CN5P9Pkun/Tpbt/0ya8P9KnPL/R53z/0Se8/9DnvP/RJvt/0ed7v9Mn/H/UqHz/1ii9f9dovb/YKD0/2Kc8f9hl+z/X5Ho/12N5P9biuH/WYrh/1mM4/9Zj+b/WZTq/1iZ7/9XnfP/VaD2/1Kj9/9PpPj/TaT4/0yk+P9Po/P/UqT0/1en9/9eqfr/ZKv9/2qr/f9tqfz/b6b5/26h9f9snPD/apfs/2iU6v9mlOn/ZZXr/2WZ7v9lnfP/ZaL3/2Sn+/9iqv7/X6z//1yu//9arv//WK7//1ur+P9erPr/Y6/9/2qy//9xtP//d7T//3qz//98r///e6r8/3ml+P92oPP/dJ3x/3Kc8P9ynvL/caL1/3Gm+v9xq///cLD//260//9stv//abj//2e4//9muP//Y6/6/2ax/P9stP//c7f//3q5//+Auv//g7j//4W0//+Er/7/gan5/36k9f98ofL/eqDx/3mi8/95pff/ear8/3mw//95tf//d7n//3W8//9zvv//cb///3C///9mrvT/arD2/2+y+v92tf3/fbj//4O4//+Gtv//h7L9/4Ws+P+CpvL/f6Du/3yd6v96nOr/eZ3s/3mh7/96p/X/eq37/3qz//95t///eLv//3a9//90vv//c77//2Ol5/9mp+n/a6rs/3Ks8P95rvL/fq7z/4Gs8f+Bp+3/f6Ho/3ua4v93lNz/c5DZ/3GO2P9wkNr/cJTe/3Ka5P9zoev/c6fx/3Ot9v9ysfr/cbP8/2+1/v9utv7/WZbT/1yY1P9im9f/aJ3b/26f3f9znt3/dZvb/3SV1v9xjtD/bIbJ/2d/w/9je7//YXm+/2B7wP9ggMX/YobL/2SN0v9llNn/Zpvf/2Wf5P9kouf/Y6Tp/2Ol6f9Nhbr/UIa8/1WIv/9bi8H/YYvD/2SKw/9lhr//ZH+6/193s/9abqv/VGek/09ioP9NYJ//TGKh/01npv9Pba3/UXW1/1N9vf9UhMP/VYrJ/1SNzP9UkM7/U5HP/0N0ov9FdqP/Snim/1B5qP9Uean/V3eo/1dypP9Va57/T2GV/0lYjf9CT4X/PUqB/zpIf/85SYH/Ok6H/zxWjv8/Xpf/Qmef/0Rup/9FdK3/RXmx/0R7tP9EfbX/PmmO/0BqkP9FbJL/Sm2U/05tlf9QapP/UGSO/0xchv9FUX3/Pkd0/zY+bP8wN2b/LTVl/yw3Z/8tPG3/MER1/zNNfv83Vof/OV6P/zpllv87aZr/O2yd/ztunv9CZ4L/RGiE/0lqhv9Naoj/UWqI/1Jmhf9RX4D/TFZ3/0VLbv89P2P/NTZb/y4vVf8qLFP/KS5V/yo0W/8uPGT/MUVu/zVPd/84V4D/Ol6H/zpjjP86Zo//OmiQ/1Buf/9Sb4H/VnGD/1txhP9ecIT/X2yB/11le/9YW3L/UE9o/0dDXf8+OVT/NzJO/zMvTP8yMU//MzdV/zc/Xv87SWj/P1Ny/0Jce/9EY4L/RWiH/0Vriv9FbYz/Zn6E/2h/hf9sgIf/cYGJ/3SAif91fIb/cnSA/21qd/9kXmz/W1Fh/1JHWP9LQFL/Rz1Q/0Y/Uv9HRFn/S01i/09XbP9TYXb/Vmp//1hxh/9Zdoz/WXqP/1l7kP+Bk47/hJSP/4iWkf+NlpP/kJWT/5GRkP+Oior/iH+B/4Bzdv93Z2v/blxi/2dVXP9iUlr/YVRd/2NaZP9mY23/a213/293gv9ygIv/dIeS/3SMl/90j5r/dJGb/56pmP+hqpn/payc/6qtnv+urJ7/r6mc/6yilv+nl43/n4uD/5V/eP+MdW//hW5p/4FraP+AbWv/gnNy/4Z8e/+Khob/jpCQ/5GZmf+SoKD/k6Wl/5Knp/+Sqan/uL2g/7u+of+/wKT/xcKm/8nCp//KvqX/ybig/8OumP+8oo7/s5eE/6qNe/+jhnb/oIR1/5+GeP+hjH//pJWJ/6ifk/+sqZ3/rrGm/6+3rP+vvLH/r76z/66/tP/My6L/z82k/9TPp//a0ar/39Kr/+HPqv/gyab/28Ce/9S1lf/Mqov/xKCE/72af/+6mH7/uZuB/7uhiP++qZL/wrOc/8W8pv/HxK7/x8q0/8fOuP/G0Lr/xdG7/9rTnv/d1aH/49ik/+nbqP/u3Kr/8dqp//HUpv/tzJ//58KW/9+3jv/Xrob/0amC/86ngf/NqYX/z7CM/9K4lf/VwZ//2Mqp/9nRsP/Z17b/2Nq5/9fcu//W3bz/4taW/+bYmP/r25z/8t+h//jgo//836T//Nqh//nTm//zyZP/7L+L/+W3hP/fsoD/3LCA/9uzhP/duYv/4MGU/+PKnf/k0qb/5dit/+Tdsv/j4LX/4eG2/+Dit//m1Yv/6tiO//Dbkv/335f//uGa///hm///3Zn//9aU//vNjf/0xIX/7rt//+i2e//ltXv/5bh//+a9hv/oxY7/686X/+zVoP/s26b/6t+q/+jhrP/m4q3/5OKu/+nUgP/t1oP/89qH//vejP//4ZH//+GS///ekf//14z//8+F//vGfv/0vnj/77l1/+y4df/runn/7MB//+7HiP/wz5D/8daX//Dbnf/t3qD/6t+i/+jgo//m4KP/7NN3/+/Vev/22X///t6E///hif//4Yv//9+K///Zhf//0X///8h4//rAcv/1u2//8rpv//G8c//ywnn/88mB//TQif/01pD/8tqV/+/dl//s3Zn/6d2Z/+fdmf/v1HH/89Z0//raef//33///+OE///jhv//4YX//9uB///Te///y3X//8Nv//u+bP/3vWz/9r9v//fEdf/4yn3/+NGE//fWiv/12o7/8dyR/+3ckf/q3JH/6NuQ//TWbv/42HH//912///ifP//5YH//+aE///kg///3n///9d6///Oc///x23//8Jq//3Aav/8wm3//Mdz//zNev/804H/+9iH//jbiv/03Iz/79yM/+vbjP/p24v/+Nht//zbcP//33X//+R7///ogP//6YP//+eD///if///2nn//9Jz///Kbf//xWr//8Nq///Fbf//yXL//895///VgP/+2YX/+9yI//bdiv/x3Yn/7dyJ/+vbiP/62m3//t1w///hdf//5nv//+qA///rg///6YP//+R////cev//1HP//8xu///Hav//xWr//8dt///Lcv//0Xn//9Z////bhP/83Yj/+N6J//LdiP/u3If/7NuH/w==" },
        { "jygGHYJCPKh2uIWJVwmbpCB3CGGI", 32, 23, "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Hhs5/x4aNv8gGjL/Ixsv/ygeLf8uIiz/MyUq/zgnJ/87JyL/PCYc/zsjFP86IA3/Oh4H/zwfBf9BIwb/SCkL/1EyE/9aOxv/YUIj/2VGKP9lRyr/YUQp/1o+Jf9RNx//SC8Z/0AoFP86IxD/Nh8O/zMdDP8yHAz/IR8//yAePf8gHTr/IBw2/yIcM/8lHTD/KiAv/zEkLv83KC3/PCsq/0AsJv9BKyD/QSkZ/0AmEv9AJA3/QiUK/0YoC/9NLhD/VTYX/10+Hv9kRSX/Z0kq/2dJLP9jRyv/XUEn/1U6Iv9ONB7/Ry4a/0IqF/8/Jxb/PSYV/zwlFf8jIUD/IiA+/yIfO/8iHjj/JB41/yggM/8uJDL/NSgx/zwtMf9CMS//RzIs/0kyJ/9JMCD/SS4a/0ksFP9LLRL/TzAT/1U1Fv9cPBz/Y0Qj/2lKKv9sTS7/a00v/2hKLv9iRSv/W0An/1Q6I/9PNSH/SzIf/0kxH/9IMB//RzAg/yUjQf8lIj//JSE9/yUgOf8oITf/LCM1/zIoNf86LTX/QjI2/0k3Nf9OOjL/UTou/1I5KP9SNyL/UjYd/1Q2Gv9XOBv/XT0e/2RDI/9qSin/b08u/3FSMv9wUTP/bE8y/2dKL/9gRSz/W0Ap/1Y8KP9UOyf/Ujoo/1I6Kf9SOyr/JyVC/yckQf8nIz7/KCM7/yskOf8vJzj/Nis4/z8yOf9IODr/Tz06/1VBOf9ZQjX/WkEw/1tAKv9bPiX/XT8i/2BBIv9lRSX/akop/3BPLv90VDP/dVY2/3RVNv9wUjX/a00y/2VJMP9gRS7/XEIt/1tBLv9aQi//W0Mx/1tDMv8pJkP/KSZC/yklP/8qJTz/LSY6/zMpOv86Lzv/QzY9/009Pv9VQz//XEc+/2BJO/9iSTf/Y0cx/2NGLP9lRin/Z0gp/2tLKv9wTy7/dVQy/3hXNv94WDj/d1c4/3JUN/9tUDT/aEsy/2NIMP9hRjD/YEYy/2BHNP9hSDf/Ykk4/ysoRP8rJ0P/KyZA/ywmPv8vKDz/NSw8/z0yPf9HOT//UUBC/1pHQ/9hTEP/Zk5A/2hOPP9pTTf/akwy/2tML/9tTS7/cFAv/3RTMv94VzX/elk4/3paOf94WDn/dFU3/25QNf9pTDL/ZUkx/2NIMv9iSDT/Y0o3/2VMOv9mTTv/LChF/ywoQ/8sJ0H/LSc+/zEpPf83LT3/PzM+/0k7Qf9TQ0T/XUpG/2RPRv9qUkT/bFJA/21RO/9uUDb/b1Ay/3BQMf9zUzH/d1Y0/3pZN/98Wzn/e1s6/3hZOf90VTf/blA0/2lMMv9lSTH/ZEky/2RJNf9lSzj/Z007/2hPPf8sKUX/LChD/ywoQf8uKD//MSo9/zcuPf9AND//SjxC/1VERf9eS0f/ZlFH/2tURf9uVEH/b1M8/3BSOP9xUTT/clIy/3VUM/94VzX/e1o3/3xbOf97Wzr/eFk5/3RVN/9uUDT/aUwy/2VJMf9kSTL/ZEo1/2ZMOf9nTjz/aFA+/w==" },
    };

    [Theory]
    [MemberData(nameof(ReferenceRenderings))]
    public void ToRgba_MatchesReferenceImplementation(string hash, int width, int height, string expectedRgba)
    {
        var rgba = ThumbHash.ToRgba(Convert.FromBase64String(hash), out var w, out var h);

        w.Should().Be(width);
        h.Should().Be(height);
        var expected = Convert.FromBase64String(expectedRgba);
        rgba.Length.Should().Be(expected.Length);
        for (var i = 0; i < rgba.Length; i++)
        {
            Math.Abs(rgba[i] - expected[i]).Should().BeLessThanOrEqualTo(1, $"byte {i} should match the reference rendering");
        }
    }

    [Fact]
    public void Similarity_SeparatesSameSceneFromDifferentScenes()
    {
        var all = new Dictionary<string, string>
        {
            ["beach_a"] = ThumbHashSamples.BeachA,
            ["beach_b"] = ThumbHashSamples.BeachB,
            ["beach_c"] = ThumbHashSamples.BeachC,
            ["portrait"] = ThumbHashSamples.BeachPortrait,
            ["room"] = ThumbHashSamples.Room,
            ["forest"] = ThumbHashSamples.Forest,
        };
        foreach (var (ka, a) in all)
        {
            output.WriteLine(ka + ": " + string.Join("  ", all.Select(kv => $"{kv.Key}={ThumbHash.Similarity(a, kv.Value):0.000}")));
        }

        ThumbHash.Similarity(ThumbHashSamples.BeachA, ThumbHashSamples.BeachA).Should().BeApproximately(1, 1e-9);
        ThumbHash.Similarity(ThumbHashSamples.BeachA, ThumbHashSamples.BeachB).Should().BeGreaterThan(0.85);
        ThumbHash.Similarity(ThumbHashSamples.BeachA, ThumbHashSamples.BeachC).Should().BeGreaterThan(0.85);
        ThumbHash.Similarity(ThumbHashSamples.BeachA, ThumbHashSamples.Room).Should().BeLessThan(0.6);
        ThumbHash.Similarity(ThumbHashSamples.BeachA, ThumbHashSamples.Forest).Should().BeLessThan(0.6);
        ThumbHash.Similarity(ThumbHashSamples.Room, ThumbHashSamples.Forest).Should().BeLessThan(0.6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAE=")]
    public void TryDecode_RejectsMissingOrMalformedHashes(string? hash)
    {
        ThumbHash.TryDecode(hash, out _).Should().BeFalse();
        ThumbHash.Similarity(hash, ThumbHashSamples.BeachA).Should().BeNull();
    }
}
