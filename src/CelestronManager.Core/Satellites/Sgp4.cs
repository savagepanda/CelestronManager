using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Satellites;

/// <summary>
/// The SGP4 orbit model for near-Earth satellites (period under 225 minutes: the ISS, Hubble,
/// Starlink and nearly everything bright enough to follow with a telescope), as in Vallado et al.,
/// "Revisiting Spacetrack Report #3" (2006), with WGS-72 constants as the element sets assume.
/// Deep-space orbits (SDP4) are not modelled: <see cref="IsSupported"/> is false for them.
/// <para>
/// Positions are in kilometres and velocities in km/s, in the TEME frame (true equator, mean equinox)
/// of the element set; <see cref="Geodesy.TemeToEcef"/> turns them Earth-fixed.
/// </para>
/// </summary>
public sealed class Sgp4
{
    // WGS-72.
    private const double Mu = 398600.8;
    private const double Re = 6378.135;
    private static readonly double Xke = 60.0 / Math.Sqrt(Re * Re * Re / Mu);
    private const double J2 = 0.001082616;
    private const double J3 = -0.00000253881;
    private const double J4 = -0.00000165597;
    private const double J3OverJ2 = J3 / J2;
    private const double TwoPi = 2 * Math.PI;
    private const double X2o3 = 2.0 / 3.0;

    public Tle Elements { get; }

    /// <summary>False for deep-space orbits (period of 225 minutes or more), which need SDP4.</summary>
    public bool IsSupported { get; }

    // Initialised values.
    private readonly double _ecco, _inclo, _nodeo, _argpo, _mo, _bstar, _noUnkozai;
    private readonly bool _isimp;
    private readonly double _con41, _cc1, _cc4, _cc5, _d2, _d3, _d4, _delmo, _eta, _argpdot, _omgcof, _sinmao;
    private readonly double _t2cof, _t3cof, _t4cof, _t5cof, _x1mth2, _x7thm1, _mdot, _nodedot, _xlcof, _xmcof, _nodecf, _aycof;

    public Sgp4(Tle tle)
    {
        Elements = tle;
        const double deg = Math.PI / 180;
        _ecco = tle.Eccentricity;
        _inclo = tle.InclinationDeg * deg;
        _nodeo = tle.RaanDeg * deg;
        _argpo = tle.ArgPerigeeDeg * deg;
        _mo = tle.MeanAnomalyDeg * deg;
        _bstar = tle.BStar;
        double noKozai = tle.MeanMotionRevPerDay * TwoPi / 1440.0; // rad/min

        double ss = 78.0 / Re + 1.0;
        double qzms2t = Math.Pow((120.0 - 78.0) / Re, 4);
        const double temp4 = 1.5e-12;

        // initl: recover the original mean motion and semi-major axis.
        double eccsq = _ecco * _ecco;
        double omeosq = 1.0 - eccsq;
        double rteosq = Math.Sqrt(omeosq);
        double cosio = Math.Cos(_inclo);
        double cosio2 = cosio * cosio;
        double ak = Math.Pow(Xke / noKozai, X2o3);
        double d1 = 0.75 * J2 * (3.0 * cosio2 - 1.0) / (rteosq * omeosq);
        double del = d1 / (ak * ak);
        double adel = ak * (1.0 - del * del - del * (1.0 / 3.0 + 134.0 * del * del / 81.0));
        del = d1 / (adel * adel);
        _noUnkozai = noKozai / (1.0 + del);
        double ao = Math.Pow(Xke / _noUnkozai, X2o3);
        double sinio = Math.Sin(_inclo);
        double po = ao * omeosq;
        double con42 = 1.0 - 5.0 * cosio2;
        _con41 = -con42 - cosio2 - cosio2;
        double posq = po * po;
        double rp = ao * (1.0 - _ecco);

        IsSupported = TwoPi / _noUnkozai < 225.0 && _ecco < 1.0 && omeosq > 0;
        if (!IsSupported) return;

        _isimp = rp < 220.0 / Re + 1.0;
        double sfour = ss, qzms24 = qzms2t;
        double perige = (rp - 1.0) * Re;
        if (perige < 156.0)
        {
            sfour = perige - 78.0;
            if (perige < 98.0) sfour = 20.0;
            qzms24 = Math.Pow((120.0 - sfour) / Re, 4);
            sfour = sfour / Re + 1.0;
        }
        double pinvsq = 1.0 / posq;
        double tsi = 1.0 / (ao - sfour);
        _eta = ao * _ecco * tsi;
        double etasq = _eta * _eta;
        double eeta = _ecco * _eta;
        double psisq = Math.Abs(1.0 - etasq);
        double coef = qzms24 * Math.Pow(tsi, 4);
        double coef1 = coef / Math.Pow(psisq, 3.5);
        double cc2 = coef1 * _noUnkozai * (ao * (1.0 + 1.5 * etasq + eeta * (4.0 + etasq)) +
                     0.375 * J2 * tsi / psisq * _con41 * (8.0 + 3.0 * etasq * (8.0 + etasq)));
        _cc1 = _bstar * cc2;
        double cc3 = _ecco > 1.0e-4 ? -2.0 * coef * tsi * J3OverJ2 * _noUnkozai * sinio / _ecco : 0;
        _x1mth2 = 1.0 - cosio2;
        _cc4 = 2.0 * _noUnkozai * coef1 * ao * omeosq *
               (_eta * (2.0 + 0.5 * etasq) + _ecco * (0.5 + 2.0 * etasq) -
                J2 * tsi / (ao * psisq) * (-3.0 * _con41 * (1.0 - 2.0 * eeta + etasq * (1.5 - 0.5 * eeta)) +
                                          0.75 * _x1mth2 * (2.0 * etasq - eeta * (1.0 + etasq)) * Math.Cos(2.0 * _argpo)));
        _cc5 = 2.0 * coef1 * ao * omeosq * (1.0 + 2.75 * (etasq + eeta) + eeta * etasq);
        double cosio4 = cosio2 * cosio2;
        double temp1 = 1.5 * J2 * pinvsq * _noUnkozai;
        double temp2 = 0.5 * temp1 * J2 * pinvsq;
        double temp3 = -0.46875 * J4 * pinvsq * pinvsq * _noUnkozai;
        _mdot = _noUnkozai + 0.5 * temp1 * rteosq * _con41 + 0.0625 * temp2 * rteosq * (13.0 - 78.0 * cosio2 + 137.0 * cosio4);
        _argpdot = -0.5 * temp1 * con42 + 0.0625 * temp2 * (7.0 - 114.0 * cosio2 + 395.0 * cosio4) +
                   temp3 * (3.0 - 36.0 * cosio2 + 49.0 * cosio4);
        double xhdot1 = -temp1 * cosio;
        _nodedot = xhdot1 + (0.5 * temp2 * (4.0 - 19.0 * cosio2) + 2.0 * temp3 * (3.0 - 7.0 * cosio2)) * cosio;
        _omgcof = _bstar * cc3 * Math.Cos(_argpo);
        _xmcof = _ecco > 1.0e-4 ? -X2o3 * coef * _bstar / eeta : 0;
        _nodecf = 3.5 * omeosq * xhdot1 * _cc1;
        _t2cof = 1.5 * _cc1;
        _xlcof = Math.Abs(cosio + 1.0) > 1.5e-12
            ? -0.25 * J3OverJ2 * sinio * (3.0 + 5.0 * cosio) / (1.0 + cosio)
            : -0.25 * J3OverJ2 * sinio * (3.0 + 5.0 * cosio) / temp4;
        _aycof = -0.5 * J3OverJ2 * sinio;
        _delmo = Math.Pow(1.0 + _eta * Math.Cos(_mo), 3);
        _sinmao = Math.Sin(_mo);
        _x7thm1 = 7.0 * cosio2 - 1.0;

        if (!_isimp)
        {
            double cc1sq = _cc1 * _cc1;
            _d2 = 4.0 * ao * tsi * cc1sq;
            double temp = _d2 * tsi * _cc1 / 3.0;
            _d3 = (17.0 * ao + sfour) * temp;
            _d4 = 0.5 * temp * ao * tsi * (221.0 * ao + 31.0 * sfour) * _cc1;
            _t3cof = _d2 + 2.0 * cc1sq;
            _t4cof = 0.25 * (3.0 * _d3 + _cc1 * (12.0 * _d2 + 10.0 * cc1sq));
            _t5cof = 0.2 * (3.0 * _d4 + 12.0 * _cc1 * _d3 + 6.0 * _d2 * _d2 + 15.0 * cc1sq * (2.0 * _d2 + cc1sq));
        }
    }

    /// <summary>Position and velocity at a time, or null if the model fails (decayed, or a deep-space orbit).</summary>
    public (Vec3 PositionKm, Vec3 VelocityKmPerSec)? Propagate(DateTime utc) =>
        PropagateMinutes((utc - Elements.EpochUtc).TotalMinutes);

    /// <summary>Position and velocity <paramref name="tsince"/> minutes after the epoch, or null if the model fails.</summary>
    public (Vec3 PositionKm, Vec3 VelocityKmPerSec)? PropagateMinutes(double tsince)
    {
        if (!IsSupported) return null;
        double vkmpersec = Re * Xke / 60.0;
        double t = tsince;

        // Secular gravity and atmospheric drag.
        double xmdf = _mo + _mdot * t;
        double argpdf = _argpo + _argpdot * t;
        double nodedf = _nodeo + _nodedot * t;
        double argpm = argpdf;
        double mm = xmdf;
        double t2 = t * t;
        double nodem = nodedf + _nodecf * t2;
        double tempa = 1.0 - _cc1 * t;
        double tempe = _bstar * _cc4 * t;
        double templ = _t2cof * t2;
        if (!_isimp)
        {
            double delomg = _omgcof * t;
            double delmtemp = 1.0 + _eta * Math.Cos(xmdf);
            double delm = _xmcof * (delmtemp * delmtemp * delmtemp - _delmo);
            double delta = delomg + delm;
            mm = xmdf + delta;
            argpm = argpdf - delta;
            double t3 = t2 * t, t4 = t3 * t;
            tempa = tempa - _d2 * t2 - _d3 * t3 - _d4 * t4;
            tempe += _bstar * _cc5 * (Math.Sin(mm) - _sinmao);
            templ += _t3cof * t3 + t4 * (_t4cof + t * _t5cof);
        }

        double nm = _noUnkozai;
        double em = _ecco;
        double inclm = _inclo;
        if (nm <= 0) return null;
        double am = Math.Pow(Xke / nm, X2o3) * tempa * tempa;
        nm = Xke / Math.Pow(am, 1.5);
        em -= tempe;
        if (em >= 1.0 || em < -0.001) return null;
        if (em < 1.0e-6) em = 1.0e-6;
        mm += _noUnkozai * templ;
        double xlm = mm + argpm + nodem;
        nodem %= TwoPi;
        argpm %= TwoPi;
        xlm %= TwoPi;
        mm = (xlm - argpm - nodem) % TwoPi;

        double sinip = Math.Sin(inclm), cosip = Math.Cos(inclm);

        // Long-period periodics.
        double axnl = em * Math.Cos(argpm);
        double temp0 = 1.0 / (am * (1.0 - em * em));
        double aynl = em * Math.Sin(argpm) + temp0 * _aycof;
        double xl = mm + argpm + nodem + temp0 * _xlcof * axnl;

        // Kepler's equation.
        double u = (xl - nodem) % TwoPi;
        double eo1 = u, tem5 = 9999.9, sineo1 = 0, coseo1 = 0;
        for (int ktr = 1; Math.Abs(tem5) >= 1.0e-12 && ktr <= 10; ktr++)
        {
            sineo1 = Math.Sin(eo1);
            coseo1 = Math.Cos(eo1);
            tem5 = 1.0 - coseo1 * axnl - sineo1 * aynl;
            tem5 = (u - aynl * coseo1 + axnl * sineo1 - eo1) / tem5;
            if (Math.Abs(tem5) >= 0.95) tem5 = tem5 > 0 ? 0.95 : -0.95;
            eo1 += tem5;
        }

        // Short-period periodics.
        double ecose = axnl * coseo1 + aynl * sineo1;
        double esine = axnl * sineo1 - aynl * coseo1;
        double el2 = axnl * axnl + aynl * aynl;
        double pl = am * (1.0 - el2);
        if (pl < 0) return null;
        double rl = am * (1.0 - ecose);
        double rdotl = Math.Sqrt(am) * esine / rl;
        double rvdotl = Math.Sqrt(pl) / rl;
        double betal = Math.Sqrt(1.0 - el2);
        double tmp = esine / (1.0 + betal);
        double sinu = am / rl * (sineo1 - aynl - axnl * tmp);
        double cosu = am / rl * (coseo1 - axnl + aynl * tmp);
        double su = Math.Atan2(sinu, cosu);
        double sin2u = (cosu + cosu) * sinu;
        double cos2u = 1.0 - 2.0 * sinu * sinu;
        double temp = 1.0 / pl;
        double temp1 = 0.5 * J2 * temp;
        double temp2 = temp1 * temp;

        double mrt = rl * (1.0 - 1.5 * temp2 * betal * _con41) + 0.5 * temp1 * _x1mth2 * cos2u;
        su -= 0.25 * temp2 * _x7thm1 * sin2u;
        double xnode = nodem + 1.5 * temp2 * cosip * sin2u;
        double xinc = inclm + 1.5 * temp2 * cosip * sinip * cos2u;
        double mvt = rdotl - nm * temp1 * _x1mth2 * sin2u / Xke;
        double rvdot = rvdotl + nm * temp1 * (_x1mth2 * cos2u + 1.5 * _con41) / Xke;

        double sinsu = Math.Sin(su), cossu = Math.Cos(su);
        double snod = Math.Sin(xnode), cnod = Math.Cos(xnode);
        double sini = Math.Sin(xinc), cosi = Math.Cos(xinc);
        double xmx = -snod * cosi, xmy = cnod * cosi;
        double ux = xmx * sinsu + cnod * cossu;
        double uy = xmy * sinsu + snod * cossu;
        double uz = sini * sinsu;
        double vx = xmx * cossu - cnod * sinsu;
        double vy = xmy * cossu - snod * sinsu;
        double vz = sini * cossu;

        if (mrt < 1.0) return null; // decayed
        var r = new Vec3(mrt * ux * Re, mrt * uy * Re, mrt * uz * Re);
        var v = new Vec3((mvt * ux + rvdot * vx) * vkmpersec, (mvt * uy + rvdot * vy) * vkmpersec, (mvt * uz + rvdot * vz) * vkmpersec);
        return (r, v);
    }
}
